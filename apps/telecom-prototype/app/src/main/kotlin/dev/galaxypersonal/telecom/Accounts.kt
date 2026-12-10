package dev.galaxypersonal.telecom

import android.content.ComponentName
import android.content.Context
import android.graphics.drawable.Icon
import android.net.Uri
import android.os.Bundle
import android.telecom.PhoneAccount
import android.telecom.PhoneAccountHandle
import android.telecom.TelecomManager
import android.util.Log

const val TAG = "TelecomProto"

/**
 * Registers a *managed* calling account (CAPABILITY_CALL_PROVIDER, not SELF_MANAGED).
 * Managed means the system dialer (Samsung Phone / AOSP Dialer) renders the call UI and the call
 * lands in the system call log. The user must enable the account in "Calling accounts"
 * (or on a test device: `adb shell telecom set-phone-account-enabled <component> <id> 0`).
 */
object Accounts {
  const val ACCOUNT_ID = "ft-prototype"
  /** Custom URI scheme so the account can be addressed without hijacking tel: by default. */
  const val SCHEME_FACETIME = "facetime-proto"

  fun handle(ctx: Context) = PhoneAccountHandle(ComponentName(ctx, ProtoConnectionService::class.java), ACCOUNT_ID)

  fun register(ctx: Context) {
    val tm = ctx.getSystemService(TelecomManager::class.java)
    val account = PhoneAccount.builder(handle(ctx), "FaceTime bridge (prototype)")
      .setShortDescription("Dummy managed ConnectionService - no Apple connectivity")
      .setCapabilities(
        PhoneAccount.CAPABILITY_CALL_PROVIDER or
          PhoneAccount.CAPABILITY_VIDEO_CALLING or
          PhoneAccount.CAPABILITY_SUPPORTS_VIDEO_CALLING
      )
      .setSupportedUriSchemes(listOf(PhoneAccount.SCHEME_TEL, SCHEME_FACETIME))
      .setAddress(Uri.fromParts(SCHEME_FACETIME, "prototype", null))
      .setIcon(Icon.createWithResource(ctx, R.drawable.ic_launcher_foreground))
      .setHighlightColor(0xFF34C759.toInt()) // iOS-style green
      .build()
    tm.registerPhoneAccount(account)
    Log.i(TAG, "registerPhoneAccount ${handle(ctx)}")
  }

  fun unregister(ctx: Context) {
    ctx.getSystemService(TelecomManager::class.java).unregisterPhoneAccount(handle(ctx))
    Log.i(TAG, "unregisterPhoneAccount")
  }

  /** Null = not registered; false = registered but the user has not enabled it yet. */
  fun isEnabled(ctx: Context): Boolean? = try {
    ctx.getSystemService(TelecomManager::class.java).getPhoneAccount(handle(ctx))?.isEnabled
  } catch (e: SecurityException) {
    Log.w(TAG, "getPhoneAccount denied (READ_PHONE_NUMBERS not granted): ${e.message}")
    null
  }

  /** Simulates an incoming FaceTime call from [caller]. Requires the account to be enabled. */
  fun simulateIncoming(ctx: Context, caller: String, video: Boolean) {
    val extras = Bundle().apply {
      putParcelable(TelecomManager.EXTRA_INCOMING_CALL_ADDRESS, Uri.fromParts(PhoneAccount.SCHEME_TEL, caller, null))
      putBoolean(EXTRA_VIDEO, video)
    }
    ctx.getSystemService(TelecomManager::class.java).addNewIncomingCall(handle(ctx), extras)
    Log.i(TAG, "addNewIncomingCall caller=$caller video=$video")
  }

  /** Places an outgoing call through this account (needs CALL_PHONE). */
  fun placeOutgoing(ctx: Context, number: String, video: Boolean) {
    val extras = Bundle().apply {
      putParcelable(TelecomManager.EXTRA_PHONE_ACCOUNT_HANDLE, handle(ctx))
      if (video) putInt(TelecomManager.EXTRA_START_CALL_WITH_VIDEO_STATE, android.telecom.VideoProfile.STATE_BIDIRECTIONAL)
    }
    ctx.getSystemService(TelecomManager::class.java)
      .placeCall(Uri.fromParts(PhoneAccount.SCHEME_TEL, number, null), extras)
    Log.i(TAG, "placeCall number=$number video=$video")
  }

  const val EXTRA_VIDEO = "dev.galaxypersonal.telecom.VIDEO"
}
