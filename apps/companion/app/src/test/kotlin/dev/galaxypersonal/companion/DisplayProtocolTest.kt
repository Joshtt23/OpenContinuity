package dev.galaxypersonal.companion

import dev.galaxypersonal.companion.DisplayProtocol.Action
import dev.galaxypersonal.companion.DisplayProtocol.Phone
import dev.galaxypersonal.companion.DisplayProtocol.Start
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class DisplayProtocolTest {
    private val host = "0F1E2D3C-4B5A-6978-8796-A5B4C3D2E1F0"
    private val app = "6c4df76e-2cc3-4f09-4793-586dc16a32a9"

    private fun parse(json: String) = DisplayProtocol.parse(JSONObject(json))

    @Test fun startFull() {
        assertEquals(Start(host, "DESKTOP-PC", app, "Desktop"),
            parse("""{"t":"display.start","hostUuid":"$host","hostName":"DESKTOP-PC","appUuid":"$app","appName":"Desktop"}"""))
    }

    @Test fun startKeepsUuidCase() {
        // Artemis compares the stored host UUID with String.equals: never change its case
        val s = parse("""{"t":"display.start","hostUuid":"${host.lowercase()}","appUuid":"$app"}""") as Start
        assertEquals(host.lowercase(), s.hostUuid)
        assertEquals(app, s.appUuid)
    }

    @Test fun startOptionalFields() {
        assertEquals(Start(host, null, null, "Desktop"), parse("""{"t":"display.start","hostUuid":"$host","appName":"Desktop"}"""))
        assertEquals(Start(host, null, app, null), parse("""{"t":"display.start","hostUuid":"$host","hostName":null,"appUuid":"$app","appName":""}"""))
    }

    @Test fun startRejectsBadFields() {
        assertNull(parse("""{"t":"display.start","appUuid":"$app"}"""))                                // no host
        assertNull(parse("""{"t":"display.start","hostName":"PC","appUuid":"$app"}"""))                 // host by name only: refused
        assertNull(parse("""{"t":"display.start","hostUuid":"not-a-uuid","appUuid":"$app"}"""))
        assertNull(parse("""{"t":"display.start","hostUuid":"$host"}"""))                               // no app
        assertNull(parse("""{"t":"display.start","hostUuid":"$host","appUuid":"x; rm"}"""))
        assertNull(parse("""{"t":"display.start","hostUuid":"$host","appUuid":42}"""))
        assertNull(parse("""{"t":"display.start","hostUuid":"$host","appName":"Desk\ntop"}"""))
        assertNull(parse("""{"t":"display.start","hostUuid":"$host","appName":"${"x".repeat(101)}"}"""))
        assertNull(parse("""{"t":"display.start","hostUuid":"$host","appUuid":"$app","hostName":7}"""))
        assertNull(parse("""{"t":"display.start","hostUuid":"$host ","appUuid":"$app"}"""))
        assertNull(parse("""{"t":"display.stop"}"""))
    }

    @Test fun cancel() = assertEquals(DisplayProtocol.Cancel, parse("""{"t":"display.cancel"}"""))

    @Test fun launchIsFixedComponentWithStringExtras() {
        val l = DisplayProtocol.launch(Start(host, "PC", app, "Desktop"))
        assertEquals("com.limelight.noir", l.pkg)
        assertEquals("com.limelight.ShortcutTrampoline", l.cls)
        assertEquals(listOf("UUID" to host, "Name" to "PC", "AppUUID" to app, "AppName" to "Desktop"), l.extras)
        assertEquals(listOf("UUID" to host, "AppName" to "Desktop"), DisplayProtocol.launch(Start(host, null, null, "Desktop")).extras)
    }

    @Test fun launchIgnoresUnknownFields() {
        // the PC cannot pick the component or add extras
        val s = parse("""{"t":"display.start","hostUuid":"$host","appUuid":"$app","pkg":"evil","cls":"x","extras":{"a":"b"}}""") as Start
        val l = DisplayProtocol.launch(s)
        assertEquals("com.limelight.noir", l.pkg)
        assertEquals(listOf("UUID", "AppUUID"), l.extras.map { it.first })
    }

    private val ok = Phone(installed = true, inCall = false, locked = false, interactive = true, overlay = true)

    @Test fun planLaunch() = assertEquals(Action.Launch, DisplayProtocol.plan(ok).action)

    @Test fun planNeverDuringACall() {
        val p = DisplayProtocol.plan(ok.copy(inCall = true, locked = true))
        assertEquals(Action.Fail, p.action); assertEquals("failed", p.state); assertEquals("in_call", p.why)
    }

    @Test fun planNotInstalled() = assertEquals("not_installed", DisplayProtocol.plan(ok.copy(installed = false, inCall = true)).why)

    @Test fun planLockedOrDarkNotifies() {
        val locked = DisplayProtocol.plan(ok.copy(locked = true))
        assertEquals(Action.Notify, locked.action); assertEquals("needs_tap", locked.state); assertEquals("locked", locked.why)
        assertEquals("screen_off", DisplayProtocol.plan(ok.copy(interactive = false)).why)
        assertEquals("no_overlay", DisplayProtocol.plan(ok.copy(overlay = false)).why)
    }

    @Test fun stateMessage() {
        val m = DisplayProtocol.state("failed", "in_call")
        assertEquals("""{"t":"display.state","state":"failed","why":"in_call"}""", JSONObject(m.toString()).let {
            """{"t":"${it.getString("t")}","state":"${it.getString("state")}","why":"${it.getString("why")}"}""" })
    }
}
