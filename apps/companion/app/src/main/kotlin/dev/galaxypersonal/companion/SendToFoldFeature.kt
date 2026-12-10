package dev.galaxypersonal.companion

import android.content.Context
import org.json.JSONObject

/**
 * Item #15 "Send to Fold" (PC -> phone) and the phone end of the file-transfer engine: every "file." message goes
 * to [FileTransfer] (files the PC sends land in Downloads; Handoff's outgoing files use the same engine).
 */
object SendToFoldFeature : Feature {
    override val types = FileTransfer.TYPES
    override fun onMessage(c: Context, m: JSONObject) = FileTransfer.onMessage(c, m)
    override fun onBinary(c: Context, data: ByteArray) { FileTransfer.onBinary(c, data) }
    override fun onDisconnected(c: Context) = FileTransfer.linkLost(c)
}
