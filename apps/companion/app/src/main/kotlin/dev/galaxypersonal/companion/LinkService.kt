package dev.galaxypersonal.companion

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ServiceInfo
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.os.BatteryManager
import android.os.Build
import android.os.IBinder
import android.util.Log
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString.Companion.toByteString
import org.json.JSONObject
import java.util.concurrent.TimeUnit

/**
 * Holds the link to the paired PC (FoldLink) while the app is enabled: a connectedDevice foreground service.
 * Messages (one type per feature, ADR-0006):
 *   phone -> PC  hello{device, key | token}, status{battery, charging}, ring.state{on}
 *   PC -> phone  welcome{pc, key?}, denied, ring, ring.stop
 */
class LinkService : Service() {

    sealed interface State {
        data object Unpaired : State
        data class Connecting(val pc: String) : State
        data class Connected(val pc: String) : State
        data class Offline(val pc: String, val why: String) : State
        data object Refused : State
    }

    companion object {
        private const val TAG = "CompanionLink"
        private const val CH_LINK = "link"
        private const val NOTE_ID = 1
        private const val CH_CAMERA_FG = "camera_in_use"
        private val _state = MutableStateFlow<State>(State.Unpaired)
        val state: StateFlow<State> = _state

        @Volatile private var current: LinkService? = null

        fun start(c: Context) {
            if (PairStore.load(c) == null) return
            c.startForegroundService(Intent(c, LinkService::class.java))
        }

        fun stop(c: Context) = c.stopService(Intent(c, LinkService::class.java))

        /** Held for each send; also around an announcement + its binary frame so nothing splits them. */
        private val sendLock = Any()
        /** Held by whoever is sending binary frames (taken before [sendLock]), so binaries of two senders never mix. */
        private val binaryLock = Any()

        /** Send to the PC if connected (used by the ringer). */
        fun send(msg: JSONObject): Boolean = synchronized(sendLock) { current?.ws?.send(msg.toString()) ?: false }
        fun sendBinary(data: ByteArray, offset: Int = 0, length: Int = data.size): Boolean = synchronized(binaryLock) {
            synchronized(sendLock) { current?.ws?.send(data.toByteString(offset, length)) ?: false }
        }
        /** A JSON announcement followed by its binary frame, back to back. */
        fun sendWithBinary(msg: JSONObject, data: ByteArray): Boolean = synchronized(binaryLock) {
            synchronized(sendLock) {
                val s = current?.ws ?: return false
                s.send(msg.toString()) && s.send(data.toByteString())
            }
        }
        /** Runs [block] (an announcement + several binary frames) with no other binary frame in between. Not on main. */
        fun <T> exclusiveBinary(block: () -> T): T = synchronized(binaryLock) { block() }
        /** Bytes waiting in the link's outgoing queue, or null when not connected. */
        fun queueSize(): Long? = current?.ws?.queueSize()
        val connected: Boolean get() = current?.ws != null

        /**
         * Camera foreground type on (CONNECTED_DEVICE|CAMERA, notification "Camera in use by <pc>" with Stop) or off
         * (CONNECTED_DEVICE, the link notification again) for webcam mode. Turning it on is only allowed while an
         * activity of the app is in the foreground and CAMERA is granted. Main thread.
         */
        fun setCameraForeground(on: Boolean, pc: String = ""): Boolean {
            val svc = current ?: return false
            if (on) svc.cameraPc = pc
            return runCatching { svc.startForeground(NOTE_ID, if (on) svc.cameraNote() else svc.note(svc.noteText), svc.fgType(on)) }
                .onSuccess { svc.cameraFg = on }
                .onFailure { Log.w(TAG, "foreground type camera=$on: ${it.message}") }.isSuccess
        }
    }

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private var loop: Job? = null
    private val wake = Channel<Unit>(Channel.CONFLATED)
    @Volatile private var ws: WebSocket? = null
    private var lastStatus: Pair<Int, Boolean>? = null
    @Volatile private var noteText = ""
    /** The camera foreground type is held (webcam session); kept when onStartCommand runs again. */
    @Volatile private var cameraFg = false
    @Volatile private var cameraPc = ""

    private fun fgType(camera: Boolean) =
        ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE or (if (camera) ServiceInfo.FOREGROUND_SERVICE_TYPE_CAMERA else 0)

    private val battery = object : BroadcastReceiver() {
        override fun onReceive(c: Context, i: Intent) = sendStatus(i)
    }

    private val net = object : ConnectivityManager.NetworkCallback() {
        override fun onAvailable(network: Network) { wake.trySend(Unit) }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        current = this
        DeskFeature.handle(this, DeskEvent.Restart(connected = false))   // Desk mode (#6): fresh process, no link yet: undo leftover quiet
        getSystemService(NotificationManager::class.java).createNotificationChannel(
            NotificationChannel(CH_LINK, "Link to PC", NotificationManager.IMPORTANCE_MIN).apply { setShowBadge(false) })
        registerReceiver(battery, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        getSystemService(ConnectivityManager::class.java).registerNetworkCallback(
            NetworkRequest.Builder().addTransportType(NetworkCapabilities.TRANSPORT_WIFI).build(), net)
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val pc = PairStore.load(this)
        val text = pc?.pcName?.let { "Connecting to $it" } ?: "Not paired"
        if (cameraFg) {
            // keep the camera type of a running webcam session; if the system refuses it now, end that session
            try { startForeground(NOTE_ID, cameraNote(), fgType(true)) } catch (e: Exception) {
                Log.w(TAG, "camera foreground type refused: ${e.message}")
                cameraFg = false
                startForeground(NOTE_ID, note(text), fgType(false))
                android.os.Handler(mainLooper).post { CameraSession.foregroundDenied() }
            }
        } else startForeground(NOTE_ID, note(text), fgType(false))
        if (pc == null) { stopSelf(); return START_NOT_STICKY }
        if (loop?.isActive != true) loop = scope.launch { run() }
        else wake.trySend(Unit)   // e.g. re-paired: try at once
        return START_STICKY
    }

    override fun onDestroy() {
        current = null
        ws?.close(1000, "stopped")
        scope.cancel()
        runCatching { unregisterReceiver(battery) }
        runCatching { getSystemService(ConnectivityManager::class.java).unregisterNetworkCallback(net) }
        Ringer.stop(this)
        val pc = PairStore.load(this)
        _state.value = if (pc == null) State.Unpaired else State.Offline(pc.pcName, "Link off")
        super.onDestroy()
    }

    private enum class Outcome { Ended, Unreachable, Refused }

    private suspend fun run() {
        var backoff = 2_000L
        while (scope.isActive) {
            val pc = PairStore.load(this) ?: break
            _state.value = State.Connecting(pc.pcName)
            var outcome = Outcome.Unreachable
            for (host in pc.hosts) {
                outcome = session(host, pc)
                if (outcome != Outcome.Unreachable) { PairStore.preferHost(this, host); break }
            }
            if (outcome == Outcome.Refused) {
                _state.value = State.Refused
                updateNote("The PC no longer knows this phone. Pair again.")
                stopSelf(); return
            }
            if (outcome == Outcome.Ended) backoff = 2_000L   // was connected: retry soon
            val name = PairStore.load(this)?.pcName ?: pc.pcName
            _state.value = State.Offline(name, if (outcome == Outcome.Ended) "Disconnected" else "PC not reachable")
            updateNote("$name not reachable")
            withTimeoutOrNull(backoff) { wake.receive() }
            backoff = (backoff * 2).coerceAtMost(60_000L)
        }
    }

    /** One connection attempt; returns when it ends. */
    private suspend fun session(host: String, pc: PairedPc): Outcome {
        val done = CompletableDeferred<Outcome>()
        var opened = false
        val trust = PinnedTrust(pc.fingerprint)
        val client = OkHttpClient.Builder()
            .sslSocketFactory(trust.socketFactory(), trust)
            .hostnameVerifier { _, _ -> true }               // the certificate pin is the check (see PinnedTrust)
            .connectTimeout(4, TimeUnit.SECONDS)
            .pingInterval(25, TimeUnit.SECONDS)
            .build()
        val req = Request.Builder().url("wss://$host:${pc.port}/link").build()
        val socket = client.newWebSocket(req, object : WebSocketListener() {
            override fun onOpen(webSocket: WebSocket, response: Response) {
                opened = true
                val hello = JSONObject().put("t", "hello").put("device", deviceName())
                if (pc.key != null) hello.put("key", pc.key) else if (pc.token != null) hello.put("token", pc.token)
                webSocket.send(hello.toString())
            }

            override fun onMessage(webSocket: WebSocket, text: String) {
                val m = runCatching { JSONObject(text) }.getOrNull() ?: return
                when (m.optString("t")) {
                    "welcome" -> {
                        m.optString("key").takeIf { it.isNotEmpty() }?.let { PairStore.paired(this@LinkService, it, m.optString("pc", pc.pcName)) }
                        val name = m.optString("pc", pc.pcName)
                        ws = webSocket
                        _state.value = State.Connected(name)
                        updateNote("Connected to $name")
                        lastStatus = null
                        registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))?.let { sendStatus(it) }
                        Features.all.forEach { it.onConnected(this@LinkService) }
                    }
                    "denied" -> done.complete(Outcome.Refused)
                    else -> Features.dispatch(this@LinkService, m)
                }
            }

            override fun onMessage(webSocket: WebSocket, bytes: okio.ByteString) {
                val data = bytes.toByteArray()
                Features.all.forEach { it.onBinary(this@LinkService, data) }
            }

            override fun onClosing(webSocket: WebSocket, code: Int, reason: String) { webSocket.close(1000, null) }
            override fun onClosed(webSocket: WebSocket, code: Int, reason: String) { done.complete(if (code == 1008) Outcome.Refused else Outcome.Ended) }
            override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                Log.i(TAG, "$host: ${t.message}")
                done.complete(if (opened) Outcome.Ended else Outcome.Unreachable)
            }
        })
        return try { done.await() } catch (e: CancellationException) { socket.cancel(); throw e } finally {
            if (ws === socket) { ws = null; Features.all.forEach { it.onDisconnected(this@LinkService) } }
            client.dispatcher.executorService.shutdown()
        }
    }

    private fun sendStatus(i: Intent) {
        val level = i.getIntExtra(BatteryManager.EXTRA_LEVEL, -1)
        val scale = i.getIntExtra(BatteryManager.EXTRA_SCALE, 100)
        if (level < 0) return
        val pct = level * 100 / scale
        val st = i.getIntExtra(BatteryManager.EXTRA_STATUS, -1)
        val charging = st == BatteryManager.BATTERY_STATUS_CHARGING || st == BatteryManager.BATTERY_STATUS_FULL
        if (lastStatus == pct to charging) return
        val s = ws ?: return
        if (synchronized(sendLock) { s.send(JSONObject().put("t", "status").put("battery", pct).put("charging", charging).toString()) }) lastStatus = pct to charging
    }

    private fun deviceName(): String =
        android.provider.Settings.Global.getString(contentResolver, android.provider.Settings.Global.DEVICE_NAME) ?: Build.MODEL

    private fun note(text: String): Notification =
        Notification.Builder(this, CH_LINK)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle(text.also { noteText = it })
            .setOngoing(true)
            .setContentIntent(PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE))
            .build()

    private fun updateNote(text: String) {
        noteText = text
        getSystemService(NotificationManager::class.java).notify(NOTE_ID, if (cameraFg) cameraNote() else note(text))
    }

    /** The foreground notification while a webcam session holds the camera: shown (default importance), with Stop. */
    private fun cameraNote(): Notification {
        getSystemService(NotificationManager::class.java).createNotificationChannel(
            NotificationChannel(CH_CAMERA_FG, "Camera in use by PC", NotificationManager.IMPORTANCE_DEFAULT).apply {
                setSound(null, null); setShowBadge(false)
            })
        val stop = PendingIntent.getBroadcast(this, 0, Intent(this, CameraStopReceiver::class.java), PendingIntent.FLAG_IMMUTABLE)
        return Notification.Builder(this, CH_CAMERA_FG)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle("Camera in use by ${cameraPc.ifEmpty { "your PC" }}")
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setCategory(Notification.CATEGORY_SERVICE)
            .setContentIntent(PendingIntent.getActivity(this, 0, Intent(this, CameraActivity::class.java), PendingIntent.FLAG_IMMUTABLE))
            .addAction(Notification.Action.Builder(null, "Stop", stop).build())
            .build()
    }
}

/** Restarts the link after a reboot or an app update, if a PC is paired and the link was left on. */
class StartReceiver : BroadcastReceiver() {
    override fun onReceive(c: Context, i: Intent) {
        if (Settings.linkOn(c)) LinkService.start(c)
    }
}

object Settings {
    fun linkOn(c: Context) = c.getSharedPreferences("app", Context.MODE_PRIVATE).getBoolean("link_on", true)
    fun setLinkOn(c: Context, on: Boolean) = c.getSharedPreferences("app", Context.MODE_PRIVATE).edit().putBoolean("link_on", on).apply()
}
