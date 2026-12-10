package dev.galaxypersonal.companion

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.ActivityNotFoundException
import android.content.BroadcastReceiver
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.database.ContentObserver
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.media.AudioManager
import android.media.MediaMetadata
import android.media.session.MediaController
import android.media.session.MediaSessionManager
import android.media.session.PlaybackState
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.service.notification.NotificationListenerService
import android.util.Base64
import android.util.Log
import android.view.KeyEvent
import dev.galaxypersonal.companion.MediaModel.Action
import dev.galaxypersonal.companion.MediaModel.FoldState
import dev.galaxypersonal.companion.MediaModel.PcState
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import kotlin.math.max
import kotlin.math.roundToInt

/**
 * Item #11 Universal remote (prefix "media.", docs/protocol/foldlink.md).
 *  - Fold -> PC: what plays on the Fold (active MediaSession, via the notification-listener grant) and the music
 *    volume, in media.fold.state; the PC controls it with media.fold.cmd / media.fold.vol.
 *  - PC -> Fold: what plays on the PC (media.pc.state) as a silent "PC media" notification and the PC Media panel;
 *    the phone controls it with media.pc.cmd / media.pc.vol.
 * Everything runs on the main thread (messages arrive on OkHttp's thread and are posted).
 * The PC-media notification uses MediaStyle WITHOUT a session token: the phone's own media keys/controls stay with
 * the phone's players.
 */
object MediaFeature : Feature {
    override val types = setOf("media.fold.get", "media.fold.cmd", "media.fold.vol", "media.pc.state")

    private const val TAG = "CompanionMedia"
    private const val CH_PC = "pc_media"
    private const val NOTE_ID = 11
    private const val THROTTLE_MS = 300L
    private const val ART_PX = 160
    const val VOL_STEP = 5            // Vol- / Vol+ step in 0-100 units

    private val main = Handler(Looper.getMainLooper())
    private var app: Context? = null
    private var tracking = false
    private var controllers: List<MediaController> = emptyList()
    private var lastSent: FoldState? = null
    private var lastSentAt = 0L
    private var artKey: String? = null
    private var art = ""                 // base64 JPEG of the current Fold track ("" = none)
    private var artSent: String? = null  // what the PC has
    private var forceNext = false
    private val labels = HashMap<String, String>()

    private val _pc = MutableStateFlow<PcState?>(null)
    /** What plays on the PC; null while not connected. */
    val pc: StateFlow<PcState?> = _pc
    private var dismissedTrack: String? = null
    private var noteArt: Pair<String, Bitmap?>? = null

    // ---- Feature ----

    override fun onConnected(c: Context) { main.post { start(c) } }

    override fun onDisconnected(c: Context) {
        main.post {
            stop()
            _pc.value = null
            dismissedTrack = null
            c.getSystemService(NotificationManager::class.java).cancel(NOTE_ID)
        }
    }

    override fun onMessage(c: Context, m: JSONObject) {
        main.post {
            app = c.applicationContext
            when (m.optString("t")) {
                "media.fold.get" -> { forceNext = true; flush() }
                "media.fold.cmd" -> MediaModel.parseAction(m)?.let { foldCommand(c, it) }
                "media.fold.vol" -> foldVolume(c, m)
                "media.pc.state" -> {
                    _pc.value = MediaModel.parsePcState(m, _pc.value)
                    updateNote()
                }
            }
        }
    }

    // ---- owner settings / access ----

    fun listener(c: Context) = ComponentName(c, MediaListener::class.java)

    fun hasAccess(c: Context): Boolean =
        c.getSystemService(NotificationManager::class.java).isNotificationListenerAccessGranted(listener(c))

    /** Opens the system page where the owner allows notification access for Companion. */
    fun openAccessSettings(c: Context) {
        val detail = Intent(android.provider.Settings.ACTION_NOTIFICATION_LISTENER_DETAIL_SETTINGS)
            .putExtra(android.provider.Settings.EXTRA_NOTIFICATION_LISTENER_COMPONENT_NAME, listener(c).flattenToString())
        try { c.startActivity(detail) } catch (_: ActivityNotFoundException) {
            c.startActivity(Intent(android.provider.Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS))
        }
    }

    private fun prefs(c: Context) = c.getSharedPreferences("media", Context.MODE_PRIVATE)
    fun showPc(c: Context) = prefs(c).getBoolean("show_pc", true)
    fun setShowPc(c: Context, on: Boolean) {
        prefs(c).edit().putBoolean("show_pc", on).apply()
        main.post { app = c.applicationContext; updateNote() }
    }

    /** Notification access granted or revoked (listener (dis)connected, or the app came back to the front). */
    fun accessChanged(c: Context) {
        main.post { if (tracking) { app = c.applicationContext; attachSessions(); schedule() } }
    }

    // ---- Fold media -> PC ----

    private val sessionsListener = MediaSessionManager.OnActiveSessionsChangedListener { list -> setControllers(list ?: emptyList()); schedule() }

    private val callback = object : MediaController.Callback() {
        override fun onPlaybackStateChanged(state: PlaybackState?) = schedule()
        override fun onMetadataChanged(metadata: MediaMetadata?) = schedule()
        override fun onAudioInfoChanged(info: MediaController.PlaybackInfo) = schedule()
        override fun onSessionDestroyed() = schedule()
    }

    /**
     * There is no public volume-changed broadcast; the per-device volumes live in Settings.System as "volume_*" keys
     * (e.g. volume_music_speaker; names are not public API), so watch that and ignore other keys (community).
     */
    private val volumeObserver = object : ContentObserver(main) {
        override fun onChange(selfChange: Boolean, uri: android.net.Uri?) {
            val key = uri?.lastPathSegment
            if (key == null || key.startsWith("volume_")) schedule()
        }
    }

    private val flushRunnable = Runnable { flush() }
    private var flushPending = false

    private fun start(c: Context) {
        val ctx = c.applicationContext
        app = ctx
        if (!tracking) {
            tracking = true
            ctx.contentResolver.registerContentObserver(android.provider.Settings.System.CONTENT_URI, true, volumeObserver)
        }
        attachSessions()
        lastSent = null; artSent = null; forceNext = true
        flush()
    }

    private fun stop() {
        val ctx = app ?: return
        if (!tracking) return
        tracking = false
        runCatching { ctx.contentResolver.unregisterContentObserver(volumeObserver) }
        runCatching { ctx.getSystemService(MediaSessionManager::class.java).removeOnActiveSessionsChangedListener(sessionsListener) }
        setControllers(emptyList())
        main.removeCallbacks(flushRunnable); flushPending = false
        lastSent = null; artSent = null; artKey = null; art = ""
    }

    private fun attachSessions() {
        val ctx = app ?: return
        val msm = ctx.getSystemService(MediaSessionManager::class.java)
        runCatching { msm.removeOnActiveSessionsChangedListener(sessionsListener) }
        if (!hasAccess(ctx)) { setControllers(emptyList()); return }
        try {
            msm.addOnActiveSessionsChangedListener(sessionsListener, listener(ctx), main)
            setControllers(msm.getActiveSessions(listener(ctx)))
        } catch (e: SecurityException) {
            Log.i(TAG, "no session access: ${e.message}")
            setControllers(emptyList())
        }
    }

    /** Callbacks on every session, so a different one starting to play re-picks. */
    private fun setControllers(list: List<MediaController>) {
        controllers.forEach { runCatching { it.unregisterCallback(callback) } }
        controllers = list
        list.forEach { runCatching { it.registerCallback(callback, main) } }
    }

    private fun current(): MediaController? = MediaModel.pick(controllers) { MediaModel.isPlaying(it.playbackState?.state) }

    private fun schedule() {
        if (!tracking || flushPending) return
        flushPending = true
        main.postDelayed(flushRunnable, THROTTLE_MS)
    }

    private fun flush() {
        flushPending = false
        main.removeCallbacks(flushRunnable)
        val ctx = app ?: return
        if (!tracking) return
        val s = snapshot(ctx)
        val now = SystemClock.elapsedRealtime()
        val artChanged = art != artSent
        if (!forceNext && !artChanged && !MediaModel.significant(lastSent, s, now - lastSentAt)) return
        val msg = MediaModel.foldStateJson(s, if (forceNext || artChanged) art else null)
        if (LinkService.send(msg)) { lastSent = s; lastSentAt = now; artSent = art; forceNext = false }
    }

    private fun snapshot(ctx: Context): FoldState {
        val access = hasAccess(ctx)
        val c = if (access) current() else null
        val vol = remoteVolume(c)?.let { (cur, max) -> MediaModel.indexToLevel(cur, 0, max) } ?: run {
            val am = ctx.getSystemService(AudioManager::class.java)
            val min = am.getStreamMinVolume(AudioManager.STREAM_MUSIC)
            val max = am.getStreamMaxVolume(AudioManager.STREAM_MUSIC)
            MediaModel.indexToLevel(am.getStreamVolume(AudioManager.STREAM_MUSIC), min, max)
        }
        val ps = c?.playbackState
        val md = c?.metadata
        val state = ps?.state ?: PlaybackState.STATE_NONE
        if (c == null || (md == null && state == PlaybackState.STATE_NONE)) {
            updateArt(null, null)
            return FoldState(access = access, active = false, vol = vol)
        }
        val playing = MediaModel.isPlaying(state)
        var pos = ps?.position ?: 0L
        if (ps != null && state == PlaybackState.STATE_PLAYING && ps.lastPositionUpdateTime > 0)
            pos += ((SystemClock.elapsedRealtime() - ps.lastPositionUpdateTime) * ps.playbackSpeed).toLong()
        val duration = md?.getLong(MediaMetadata.METADATA_KEY_DURATION)?.coerceAtLeast(0) ?: 0
        if (duration > 0) pos = pos.coerceAtMost(duration)
        val title = md?.getString(MediaMetadata.METADATA_KEY_TITLE) ?: md?.description?.title?.toString() ?: ""
        val artist = md?.getString(MediaMetadata.METADATA_KEY_ARTIST) ?: md?.getString(MediaMetadata.METADATA_KEY_ALBUM_ARTIST)
            ?: md?.description?.subtitle?.toString() ?: ""
        val album = md?.getString(MediaMetadata.METADATA_KEY_ALBUM) ?: ""
        updateArt(c.packageName, md)
        return FoldState(access, true, label(ctx, c.packageName), title, artist, album, playing, pos.coerceAtLeast(0), duration, vol)
    }

    private fun label(ctx: Context, pkg: String): String = labels.getOrPut(pkg) {
        try { ctx.packageManager.getApplicationLabel(ctx.packageManager.getApplicationInfo(pkg, 0)).toString() }
        catch (_: PackageManager.NameNotFoundException) { pkg }
    }

    private fun updateArt(pkg: String?, md: MediaMetadata?) {
        val bmp = md?.let {
            it.getBitmap(MediaMetadata.METADATA_KEY_ALBUM_ART) ?: it.getBitmap(MediaMetadata.METADATA_KEY_ART)
                ?: it.getBitmap(MediaMetadata.METADATA_KEY_DISPLAY_ICON)
        }
        val key = if (md == null) null else listOf(pkg, md.getString(MediaMetadata.METADATA_KEY_TITLE),
            md.getString(MediaMetadata.METADATA_KEY_ARTIST), md.getString(MediaMetadata.METADATA_KEY_ALBUM),
            bmp?.let { "${it.width}x${it.height}" }).joinToString("\u0000")
        if (key == artKey) return
        artKey = key
        art = bmp?.let { jpeg(it) } ?: ""
    }

    /** <= 160 px JPEG, base64 (no line breaks). */
    private fun jpeg(src: Bitmap): String = runCatching {
        val soft = if (src.config == Bitmap.Config.HARDWARE) src.copy(Bitmap.Config.ARGB_8888, false) else src
        val scale = minOf(1f, ART_PX.toFloat() / max(soft.width, soft.height))
        val small = if (scale < 1f) Bitmap.createScaledBitmap(soft, max(1, (soft.width * scale).roundToInt()),
            max(1, (soft.height * scale).roundToInt()), true) else soft
        val out = ByteArrayOutputStream()
        small.compress(Bitmap.CompressFormat.JPEG, 80, out)
        Base64.encodeToString(out.toByteArray(), Base64.NO_WRAP)
    }.getOrDefault("")

    private fun foldCommand(c: Context, a: Action) {
        val ctrl = if (hasAccess(c)) (current() ?: attachSessions().let { current() }) else null
        if (ctrl == null) {
            // no session visible (or no access): a media key goes to the last player, as a headset button would
            val code = when (a) {
                Action.TOGGLE -> KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE
                Action.PLAY -> KeyEvent.KEYCODE_MEDIA_PLAY
                Action.PAUSE -> KeyEvent.KEYCODE_MEDIA_PAUSE
                Action.NEXT -> KeyEvent.KEYCODE_MEDIA_NEXT
                Action.PREV -> KeyEvent.KEYCODE_MEDIA_PREVIOUS
            }
            val am = c.getSystemService(AudioManager::class.java)
            runCatching {
                am.dispatchMediaKeyEvent(KeyEvent(KeyEvent.ACTION_DOWN, code))
                am.dispatchMediaKeyEvent(KeyEvent(KeyEvent.ACTION_UP, code))
            }
        } else {
            val tc = ctrl.transportControls
            runCatching {
                when (a) {
                    Action.TOGGLE -> if (MediaModel.isPlaying(ctrl.playbackState?.state)) tc.pause() else tc.play()
                    Action.PLAY -> tc.play()
                    Action.PAUSE -> tc.pause()
                    Action.NEXT -> tc.skipToNext()
                    Action.PREV -> tc.skipToPrevious()
                }
            }.onFailure { Log.i(TAG, "command $a failed: ${it.message}") }
        }
        schedule()
    }

    /** (current, max) of a remote-playback session (cast / Spotify Connect), whose volume is not STREAM_MUSIC. */
    private fun remoteVolume(c: MediaController?): Pair<Int, Int>? {
        val info = c?.playbackInfo ?: return null
        if (info.playbackType != MediaController.PlaybackInfo.PLAYBACK_TYPE_REMOTE || info.maxVolume <= 0) return null
        return info.currentVolume to info.maxVolume
    }

    private fun foldVolume(c: Context, m: JSONObject) {
        val ctrl = if (hasAccess(c)) current() else null
        val remote = remoteVolume(ctrl)
        if (ctrl != null && remote != null) {
            val target = MediaModel.volumeTarget(m, remote.first, 0, remote.second) ?: return
            runCatching { ctrl.setVolumeTo(target, 0) }.onFailure { Log.i(TAG, "remote volume: ${it.message}") }
            forceNext = true
            schedule()
            return
        }
        val am = c.getSystemService(AudioManager::class.java)
        val min = am.getStreamMinVolume(AudioManager.STREAM_MUSIC)
        val max = am.getStreamMaxVolume(AudioManager.STREAM_MUSIC)
        val target = MediaModel.volumeTarget(m, am.getStreamVolume(AudioManager.STREAM_MUSIC), min, max) ?: return
        runCatching { am.setStreamVolume(AudioManager.STREAM_MUSIC, target, 0) }
            .onFailure { Log.i(TAG, "volume: ${it.message}") }
        forceNext = true
        schedule()
    }

    // ---- PC media on the phone ----

    /** From the notification actions and the panel. False if the PC isn't connected. */
    fun sendToPc(m: JSONObject): Boolean = LinkService.send(m)

    fun pcCommand(a: Action) = sendToPc(MediaModel.pcCmd(a))

    private const val ACT = "dev.galaxypersonal.companion.media."

    private fun updateNote() {
        val ctx = app ?: return
        val nm = ctx.getSystemService(NotificationManager::class.java)
        val s = _pc.value
        if (s == null || !s.active || !showPc(ctx) || !LinkService.connected) { nm.cancel(NOTE_ID); return }
        if (s.trackKey == dismissedTrack) return
        dismissedTrack = null
        nm.createNotificationChannel(NotificationChannel(CH_PC, "PC media", NotificationManager.IMPORTANCE_LOW).apply {
            setShowBadge(false); setSound(null, null); enableVibration(false)
        })
        fun pi(action: String, req: Int) = PendingIntent.getBroadcast(ctx, req,
            Intent(ctx, MediaActionReceiver::class.java).setAction(ACT + action), PendingIntent.FLAG_IMMUTABLE)
        fun act(icon: Int, label: String, action: String, req: Int) =
            Notification.Action.Builder(android.graphics.drawable.Icon.createWithResource(ctx, icon), label, pi(action, req)).build()
        val open = PendingIntent.getActivity(ctx, 30, Intent(ctx, PcMediaActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK), PendingIntent.FLAG_IMMUTABLE)
        val pcName = (LinkService.state.value as? LinkService.State.Connected)?.pc ?: "PC"
        val b = Notification.Builder(ctx, CH_PC)
            .setSmallIcon(R.drawable.ic_stat_media)
            .setContentTitle(s.title.ifEmpty { s.app.ifEmpty { "Playing on $pcName" } })
            .setContentText(listOf(s.artist, s.app).filter { it.isNotEmpty() }.joinToString(" · "))
            .setSubText(pcName)
            .setOnlyAlertOnce(true)
            .setShowWhen(false)
            .setCategory(Notification.CATEGORY_TRANSPORT)
            .setContentIntent(open)
            .setDeleteIntent(pi("dismiss", 31))
            .addAction(act(R.drawable.ic_media_prev, "Previous", "prev", 32))
            .addAction(if (s.playing) act(R.drawable.ic_media_pause, "Pause", "toggle", 33)
                       else act(R.drawable.ic_media_play, "Play", "toggle", 33))
            .addAction(act(R.drawable.ic_media_next, "Next", "next", 34))
            .addAction(act(R.drawable.ic_vol_down, "Volume down", "vol_down", 35))
            .addAction(act(R.drawable.ic_vol_up, "Volume up", "vol_up", 36))
            // no setMediaSession(): we never take the phone's media buttons or the media-player slot
            .setStyle(Notification.MediaStyle().setShowActionsInCompactView(0, 1, 2))
        artBitmap(s.art)?.let { b.setLargeIcon(it) }
        runCatching { nm.notify(NOTE_ID, b.build()) }.onFailure { Log.i(TAG, "notify: ${it.message}") }
    }

    fun artBitmap(art: String): Bitmap? {
        noteArt?.let { (k, bmp) -> if (k == art) return bmp }
        val bmp = if (art.isEmpty()) null else runCatching {
            val bytes = Base64.decode(art, Base64.DEFAULT)
            val o = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            BitmapFactory.decodeByteArray(bytes, 0, bytes.size, o)
            if (o.outWidth !in 1..512 || o.outHeight !in 1..512) null   // we asked for <= 160 px
            else BitmapFactory.decodeByteArray(bytes, 0, bytes.size)
        }.getOrNull()
        noteArt = art to bmp
        return bmp
    }

    internal fun onNoteAction(c: Context, action: String) {
        main.post {
            app = c.applicationContext
            when (action) {
                "prev" -> pcCommand(Action.PREV)
                "toggle" -> pcCommand(Action.TOGGLE)
                "next" -> pcCommand(Action.NEXT)
                "vol_down" -> sendToPc(MediaModel.pcVolDelta(-VOL_STEP))
                "vol_up" -> sendToPc(MediaModel.pcVolDelta(VOL_STEP))
                "dismiss" -> dismissedTrack = _pc.value?.trackKey
            }
        }
    }

    internal fun actionOf(i: Intent): String? = i.action?.takeIf { it.startsWith(ACT) }?.removePrefix(ACT)
}

/** Notification actions of the "PC media" notification (not exported). */
class MediaActionReceiver : BroadcastReceiver() {
    override fun onReceive(c: Context, i: Intent) {
        MediaFeature.actionOf(i)?.let { MediaFeature.onNoteAction(c, it) }
    }
}

/**
 * Exists so the owner can grant notification access, which is what lets Companion read and control the Fold's media
 * sessions (MediaSessionManager.getActiveSessions needs an enabled listener). Notifications themselves are ignored.
 */
class MediaListener : NotificationListenerService() {
    override fun onListenerConnected() = MediaFeature.accessChanged(this)
    override fun onListenerDisconnected() = MediaFeature.accessChanged(this)
}
