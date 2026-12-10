package dev.galaxypersonal.companion

import dev.galaxypersonal.companion.DeskLogic.HEARTBEAT_TIMEOUT_MS
import dev.galaxypersonal.companion.DeskLogic.RINGER_NORMAL
import dev.galaxypersonal.companion.DeskLogic.RINGER_SILENT
import dev.galaxypersonal.companion.DeskLogic.RINGER_VIBRATE
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class DeskLogicTest {
    private val dnd = DeskConfig(enabled = true, mode = QuietMode.DND)
    private val vib = DeskConfig(enabled = true, mode = QuietMode.VIBRATE)
    private val off = DeskConfig(enabled = false, mode = QuietMode.DND)

    private fun env(now: Long = 1_000_000, ringer: Int = RINGER_NORMAL, inCall: Boolean = false, access: Boolean = true,
                    connected: Boolean = true) =
        DeskEnv(now, ringer, inCall, access, connected)

    /** Effective actions without the watchdog bookkeeping. */
    private fun List<DeskAction>.effects() = filter { it !is DeskAction.ArmWatchdog && it != DeskAction.CancelWatchdog }

    @Test fun dndEnterAndExit() {
        val (s1, a1) = DeskLogic.step(DeskState(), dnd, env(), DeskEvent.Presence(true))
        assertEquals(listOf(DeskAction.DndOn), a1.effects())
        assertTrue(s1.active)
        assertTrue(a1.last() is DeskAction.ArmWatchdog)
        val (s2, a2) = DeskLogic.step(s1, dnd, env(), DeskEvent.Presence(false))
        assertEquals(listOf(DeskAction.DndOff), a2.effects())
        assertFalse(s2.active)
        assertEquals(DeskAction.CancelWatchdog, a2.last())
    }

    @Test fun notPresentDoesNothing() {
        val (s, a) = DeskLogic.step(DeskState(), dnd, env(), DeskEvent.Presence(false))
        assertFalse(s.active)
        assertEquals(listOf(DeskAction.CancelWatchdog), a)
    }

    @Test fun heartbeatDoesNotReapply() {
        val (s1, _) = DeskLogic.step(DeskState(), dnd, env(), DeskEvent.Presence(true))
        val (s2, a2) = DeskLogic.step(s1, dnd, env(now = 1_060_000), DeskEvent.Presence(true))
        assertTrue(a2.effects().isEmpty())
        assertEquals(DeskAction.ArmWatchdog(1_060_000 + HEARTBEAT_TIMEOUT_MS), a2.last())
        assertTrue(s2.active)
    }

    @Test fun disconnectRestores() {
        val (s1, _) = DeskLogic.step(DeskState(), dnd, env(), DeskEvent.Presence(true))
        val (s2, a2) = DeskLogic.step(s1, dnd, env(), DeskEvent.Disconnected)
        assertEquals(listOf(DeskAction.DndOff), a2.effects())
        assertFalse(s2.active); assertFalse(s2.present)
    }

    @Test fun heartbeatTimeout() {
        val (s1, _) = DeskLogic.step(DeskState(), dnd, env(now = 0), DeskEvent.Presence(true))
        // fired early (inexact alarm): keep the session, re-arm
        val (s2, a2) = DeskLogic.step(s1, dnd, env(now = HEARTBEAT_TIMEOUT_MS - 1), DeskEvent.Watchdog)
        assertTrue(s2.active); assertTrue(a2.effects().isEmpty())
        assertEquals(DeskAction.ArmWatchdog(HEARTBEAT_TIMEOUT_MS), a2.last())
        // no heartbeat for the full timeout: restore
        val (s3, a3) = DeskLogic.step(s2, dnd, env(now = HEARTBEAT_TIMEOUT_MS), DeskEvent.Watchdog)
        assertFalse(s3.active)
        assertEquals(listOf(DeskAction.DndOff, DeskAction.CancelWatchdog), a3)
    }

    @Test fun toggleOffRestores() {
        val (s1, _) = DeskLogic.step(DeskState(), vib, env(), DeskEvent.Presence(true))
        val (s2, a2) = DeskLogic.step(s1, vib.copy(enabled = false), env(ringer = RINGER_VIBRATE), DeskEvent.ConfigChanged)
        assertEquals(listOf(DeskAction.SetRinger(RINGER_NORMAL)), a2.effects())
        assertFalse(s2.active)
        assertEquals(-1, s2.savedRinger)
    }

    @Test fun disabledNeverEnters() {
        val (s, a) = DeskLogic.step(DeskState(), off, env(), DeskEvent.Presence(true))
        assertFalse(s.active); assertTrue(a.effects().isEmpty())
        assertTrue(s.present)   // remembered: turning the toggle on enters at once
        val (s2, a2) = DeskLogic.step(s, dnd, env(), DeskEvent.ConfigChanged)
        assertTrue(s2.active); assertEquals(listOf(DeskAction.DndOn), a2.effects())
    }

    @Test fun vibrateSavesAndRestores() {
        val (s1, a1) = DeskLogic.step(DeskState(), vib, env(), DeskEvent.Presence(true))
        assertEquals(listOf(DeskAction.SetRinger(RINGER_VIBRATE)), a1.effects())
        assertEquals(RINGER_NORMAL, s1.savedRinger); assertEquals(RINGER_VIBRATE, s1.setRinger)
        val (s2, a2) = DeskLogic.step(s1, vib, env(ringer = RINGER_VIBRATE), DeskEvent.Presence(false))
        assertEquals(listOf(DeskAction.SetRinger(RINGER_NORMAL)), a2.effects())
        assertEquals(-1, s2.savedRinger); assertEquals(-1, s2.setRinger)
    }

    @Test fun ownerChangedRingerMeanwhileIsRespected() {
        val (s1, _) = DeskLogic.step(DeskState(), vib, env(), DeskEvent.Presence(true))
        // owner switched to silent while at the desk: leave it
        val (s2, a2) = DeskLogic.step(s1, vib, env(ringer = RINGER_SILENT), DeskEvent.Presence(false))
        assertTrue(a2.effects().isEmpty()); assertFalse(s2.active); assertEquals(-1, s2.savedRinger)
        // owner switched back to sound while at the desk: heartbeats don't re-apply, exit doesn't touch it
        val (s3, a3) = DeskLogic.step(s1, vib, env(ringer = RINGER_NORMAL), DeskEvent.Presence(true))
        assertTrue(a3.effects().isEmpty()); assertTrue(s3.active)
        val (_, a4) = DeskLogic.step(s3, vib, env(ringer = RINGER_NORMAL), DeskEvent.Disconnected)
        assertTrue(a4.effects().isEmpty())
    }

    @Test fun alreadyQuietVibrateChangesNothing() {
        for (r in listOf(RINGER_VIBRATE, RINGER_SILENT)) {
            val (s1, a1) = DeskLogic.step(DeskState(), vib, env(ringer = r), DeskEvent.Presence(true))
            assertTrue(a1.effects().isEmpty()); assertTrue(s1.active); assertFalse(s1.applied)
            val (_, a2) = DeskLogic.step(s1, vib, env(ringer = r), DeskEvent.Presence(false))
            assertTrue(a2.effects().isEmpty())
        }
    }

    @Test fun restartWithPersistedActiveStateRestores() {
        val (dndActive, _) = DeskLogic.step(DeskState(), dnd, env(now = 5_000_000), DeskEvent.Presence(true))
        // after a reboot elapsedRealtime is small again and the link isn't up yet
        val (s1, a1) = DeskLogic.step(dndActive, dnd, env(now = 20_000), DeskEvent.Restart(connected = false))
        assertEquals(listOf(DeskAction.DndOff, DeskAction.CancelWatchdog), a1)
        assertFalse(s1.active)
        val (vibActive, _) = DeskLogic.step(DeskState(), vib, env(now = 5_000_000), DeskEvent.Presence(true))
        val (_, a2) = DeskLogic.step(vibActive, vib, env(now = 20_000, ringer = RINGER_VIBRATE), DeskEvent.Restart(connected = true))
        assertEquals(listOf(DeskAction.SetRinger(RINGER_NORMAL)), a2.effects())   // lastBeat from before the reboot: not trusted
    }

    @Test fun restartWhileConnectedKeepsSessionUnderWatchdog() {
        val (s1, _) = DeskLogic.step(DeskState(), dnd, env(now = 1_000), DeskEvent.Presence(true))
        val (s2, a2) = DeskLogic.step(s1, dnd, env(now = 2_000), DeskEvent.Restart(connected = true))
        assertTrue(s2.active); assertTrue(a2.effects().isEmpty())
        assertEquals(DeskAction.ArmWatchdog(1_000 + HEARTBEAT_TIMEOUT_MS), a2.last())
    }

    @Test fun dndWithoutPolicyAccessStaysOut() {
        val (s1, a1) = DeskLogic.step(DeskState(), dnd, env(access = false), DeskEvent.Presence(true))
        assertFalse(s1.active); assertTrue(a1.effects().isEmpty())
        // access granted later: the card's reconcile enters
        val (s2, a2) = DeskLogic.step(s1, dnd, env(access = true), DeskEvent.ConfigChanged)
        assertTrue(s2.active); assertEquals(listOf(DeskAction.DndOn), a2.effects())
    }

    @Test fun neverEntersDuringACallButAlwaysExits() {
        val (s1, a1) = DeskLogic.step(DeskState(), vib, env(inCall = true), DeskEvent.Presence(true))
        assertFalse(s1.active); assertTrue(a1.effects().isEmpty())
        val (s2, _) = DeskLogic.step(s1, vib, env(), DeskEvent.Presence(true))   // next heartbeat after the call
        assertTrue(s2.active)
        val (s3, a3) = DeskLogic.step(s2, vib, env(ringer = RINGER_VIBRATE, inCall = true), DeskEvent.Disconnected)
        assertEquals(listOf(DeskAction.SetRinger(RINGER_NORMAL)), a3.effects()); assertFalse(s3.active)
    }

    @Test fun modeChangeWhileActiveSwitchesCleanly() {
        val (s1, _) = DeskLogic.step(DeskState(), dnd, env(), DeskEvent.Presence(true))
        val (s2, a2) = DeskLogic.step(s1, vib, env(), DeskEvent.ConfigChanged)
        assertEquals(listOf(DeskAction.DndOff, DeskAction.SetRinger(RINGER_VIBRATE)), a2.effects())
        assertEquals(QuietMode.VIBRATE, s2.sessionMode)
    }

    @Test fun configChangedWithoutLinkDoesNotEnterAndExits() {
        // stored present=true, then the link went away without an onDisconnected (e.g. process killed)
        val (s1, _) = DeskLogic.step(DeskState(), off, env(), DeskEvent.Presence(true))
        val (s2, a2) = DeskLogic.step(s1, dnd, env(connected = false), DeskEvent.ConfigChanged)
        assertFalse(s2.active); assertFalse(s2.present); assertTrue(a2.effects().isEmpty())
        val (active, _) = DeskLogic.step(DeskState(), dnd, env(), DeskEvent.Presence(true))
        val (s3, a3) = DeskLogic.step(active, dnd, env(connected = false), DeskEvent.ConfigChanged)
        assertFalse(s3.active); assertEquals(listOf(DeskAction.DndOff, DeskAction.CancelWatchdog), a3)
    }

    @Test fun configChangedWithStaleHeartbeatExits() {
        val (s1, _) = DeskLogic.step(DeskState(), off, env(now = 0), DeskEvent.Presence(true))
        // toggled on long after the last heartbeat: must not enter
        val (s2, a2) = DeskLogic.step(s1, dnd, env(now = HEARTBEAT_TIMEOUT_MS), DeskEvent.ConfigChanged)
        assertFalse(s2.active); assertTrue(a2.effects().isEmpty())
        val (active, _) = DeskLogic.step(DeskState(), vib, env(now = 0), DeskEvent.Presence(true))
        val (s3, a3) = DeskLogic.step(active, vib, env(now = HEARTBEAT_TIMEOUT_MS + 5, ringer = RINGER_VIBRATE), DeskEvent.ConfigChanged)
        assertFalse(s3.active); assertEquals(listOf(DeskAction.SetRinger(RINGER_NORMAL)), a3.effects())
    }

    @Test fun latePresenceAfterDisconnectIsIgnored() {
        val (s1, _) = DeskLogic.step(DeskState(), dnd, env(), DeskEvent.Presence(true))
        val (s2, _) = DeskLogic.step(s1, dnd, env(connected = false), DeskEvent.Disconnected)
        val (s3, a3) = DeskLogic.step(s2, dnd, env(connected = false), DeskEvent.Presence(true))
        assertFalse(s3.active); assertFalse(s3.present); assertTrue(a3.effects().isEmpty())
    }

    @Test fun restartWithoutLinkInFreshProcessRestores() {
        val (s1, _) = DeskLogic.step(DeskState(), dnd, env(now = 1_000), DeskEvent.Presence(true))
        val (s2, a2) = DeskLogic.step(s1, dnd, env(now = 2_000, connected = false), DeskEvent.Restart(connected = false))
        assertFalse(s2.active); assertEquals(listOf(DeskAction.DndOff, DeskAction.CancelWatchdog), a2)
    }

    @Test fun ownerFlipBackToVibrateIsStillTheirs() {
        val (s1, _) = DeskLogic.step(DeskState(), vib, env(), DeskEvent.Presence(true))
        // owner: Vibrate -> Normal (seen through RINGER_MODE_CHANGED -> ConfigChanged) -> Vibrate again
        val (s2, a2) = DeskLogic.step(s1, vib, env(ringer = RINGER_NORMAL), DeskEvent.ConfigChanged)
        assertTrue(s2.active); assertFalse(s2.applied); assertTrue(a2.effects().isEmpty())
        val (s3, _) = DeskLogic.step(s2, vib, env(ringer = RINGER_VIBRATE), DeskEvent.ConfigChanged)
        val (s4, a4) = DeskLogic.step(s3, vib, env(ringer = RINGER_VIBRATE), DeskEvent.Presence(false))
        assertFalse(s4.active); assertTrue(a4.effects().isEmpty())   // their Vibrate stays
    }

    @Test fun parseMode() {
        assertEquals(QuietMode.VIBRATE, QuietMode.parse("VIBRATE"))
        assertEquals(QuietMode.DND, QuietMode.parse(null))
        assertEquals(QuietMode.DND, QuietMode.parse("junk"))
    }
}
