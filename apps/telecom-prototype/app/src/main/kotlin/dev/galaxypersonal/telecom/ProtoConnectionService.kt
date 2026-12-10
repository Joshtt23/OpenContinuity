package dev.galaxypersonal.telecom

import android.os.Handler
import android.os.Looper
import android.telecom.CallAudioState
import android.telecom.Connection
import android.telecom.ConnectionRequest
import android.telecom.ConnectionService
import android.telecom.DisconnectCause
import android.telecom.PhoneAccountHandle
import android.telecom.TelecomManager
import android.telecom.VideoProfile
import android.util.Log

/**
 * Dummy managed ConnectionService. No media, no network: it only exercises the Telecom surface so we
 * can observe how the system dialer (AOSP on the emulator, Samsung Phone on One UI) presents a
 * third-party call-provider account. Every state transition is logged under tag "TelecomProto" so
 * tests can assert on logcat.
 */
class ProtoConnectionService : ConnectionService() {

  override fun onCreateOutgoingConnection(account: PhoneAccountHandle?, request: ConnectionRequest): Connection {
    val video = request.videoState != VideoProfile.STATE_AUDIO_ONLY
    Log.i(TAG, "onCreateOutgoingConnection to=${request.address} video=$video")
    return ProtoConnection(outgoing = true, video = video).apply {
      setAddress(request.address, TelecomManager.PRESENTATION_ALLOWED)
      setDialing()
      // Simulate the remote side answering after 2 s.
      Handler(Looper.getMainLooper()).postDelayed({ if (state == Connection.STATE_DIALING) { setActive(); Log.i(TAG, "outgoing -> ACTIVE") } }, 2000)
    }
  }

  override fun onCreateIncomingConnection(account: PhoneAccountHandle?, request: ConnectionRequest): Connection {
    val video = request.extras?.getBoolean(Accounts.EXTRA_VIDEO) == true
    val address = request.extras?.getParcelable(TelecomManager.EXTRA_INCOMING_CALL_ADDRESS, android.net.Uri::class.java)
    Log.i(TAG, "onCreateIncomingConnection from=$address video=$video")
    return ProtoConnection(outgoing = false, video = video).apply {
      setAddress(address, TelecomManager.PRESENTATION_ALLOWED)
      setCallerDisplayName("Prototype caller", TelecomManager.PRESENTATION_ALLOWED)
      setRinging()
    }
  }

  override fun onCreateOutgoingConnectionFailed(account: PhoneAccountHandle?, request: ConnectionRequest?) {
    Log.w(TAG, "onCreateOutgoingConnectionFailed ${request?.address}")
  }

  override fun onCreateIncomingConnectionFailed(account: PhoneAccountHandle?, request: ConnectionRequest?) {
    Log.w(TAG, "onCreateIncomingConnectionFailed")
  }
}

class ProtoConnection(private val outgoing: Boolean, video: Boolean) : Connection() {
  init {
    connectionCapabilities = CAPABILITY_MUTE or CAPABILITY_SUPPORT_HOLD or CAPABILITY_HOLD or
      (if (video) CAPABILITY_SUPPORTS_VT_LOCAL_BIDIRECTIONAL or CAPABILITY_SUPPORTS_VT_REMOTE_BIDIRECTIONAL else 0)
    videoState = if (video) VideoProfile.STATE_BIDIRECTIONAL else VideoProfile.STATE_AUDIO_ONLY
    // Video calls need a VideoProvider for the dialer to show video surfaces. This stub lets us
    // observe whether Samsung's in-call UI even attempts to bind one for a 3rd-party account.
    if (video) videoProvider = StubVideoProvider()
    audioModeIsVoip = true
  }

  override fun onAnswer(videoState: Int) { Log.i(TAG, "onAnswer videoState=$videoState"); setActive() }
  override fun onAnswer() = onAnswer(VideoProfile.STATE_AUDIO_ONLY)
  override fun onReject() { Log.i(TAG, "onReject"); finish(DisconnectCause.REJECTED) }
  override fun onDisconnect() { Log.i(TAG, "onDisconnect"); finish(if (outgoing) DisconnectCause.LOCAL else DisconnectCause.LOCAL) }
  override fun onAbort() { Log.i(TAG, "onAbort"); finish(DisconnectCause.CANCELED) }
  override fun onHold() { Log.i(TAG, "onHold"); setOnHold() }
  override fun onUnhold() { Log.i(TAG, "onUnhold"); setActive() }
  override fun onShowIncomingCallUi() { Log.i(TAG, "onShowIncomingCallUi (self-managed only - unexpected for managed)") }
  @Deprecated("CallAudioState is deprecated on API 34+ but still delivered to managed connections")
  override fun onCallAudioStateChanged(state: CallAudioState?) { Log.i(TAG, "audio route=${state?.route} muted=${state?.isMuted}") }
  override fun onStateChanged(state: Int) { Log.i(TAG, "state -> ${stateToString(state)}") }

  private fun finish(cause: Int) { setDisconnected(DisconnectCause(cause)); destroy() }
}

/** Accepts every request and does nothing - just enough to see what the dialer asks for. */
class StubVideoProvider : Connection.VideoProvider() {
  override fun onSetCamera(cameraId: String?) { Log.i(TAG, "video: onSetCamera $cameraId") }
  override fun onSetPreviewSurface(surface: android.view.Surface?) { Log.i(TAG, "video: preview surface ${surface != null}") }
  override fun onSetDisplaySurface(surface: android.view.Surface?) { Log.i(TAG, "video: display surface ${surface != null}") }
  override fun onSetDeviceOrientation(rotation: Int) {}
  override fun onSetZoom(value: Float) {}
  override fun onSendSessionModifyRequest(fromProfile: VideoProfile?, toProfile: VideoProfile?) { Log.i(TAG, "video: modify request -> ${toProfile?.videoState}") }
  override fun onSendSessionModifyResponse(responseProfile: VideoProfile?) {}
  override fun onRequestCameraCapabilities() { Log.i(TAG, "video: camera caps requested") }
  override fun onRequestConnectionDataUsage() {}
  override fun onSetPauseImage(uri: android.net.Uri?) {}
}
