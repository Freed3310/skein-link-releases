package com.skeinlink.core.mirror

import com.skeinlink.core.protocol.Message
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class AdaptiveMirrorQualityTest {
    @Test
    fun `fast reports cannot manufacture a stable connection`() {
        val quality = controller()
        repeat(20) { report(quality, it.toLong(), it * 200L) }
        assertEquals(700_000, quality.bitRate(3_900))
    }

    @Test
    fun `stable high round trip time permits recovery instead of pinning the minimum`() {
        val quality = controller()
        repeat(12) { report(quality, it.toLong(), it * 1_500L, age = 2_300) }
        assertTrue(quality.bitRate(18_800) > 700_000)
    }

    @Test
    fun `loss lowers quality quickly and respects cooldown`() {
        val quality = controller()
        report(quality, 1, 0, loss = 2)
        assertEquals(450_000, quality.bitRate(100))
        report(quality, 2, 1_000, loss = 10)
        assertEquals(450_000, quality.bitRate(1_100))
        report(quality, 3, 2_500, loss = 10)
        assertEquals(250_000, quality.bitRate(2_600))
    }

    @Test
    fun `latency reduces quality without frame loss or synchronized peer clock`() {
        val quality = controller()
        report(quality, 1, 100)
        repeat(8) { report(quality, it + 2L, 1_000 + it * 1_000L, age = 1_700) }
        assertTrue(quality.bitRate(9_700) < 700_000)
    }

    @Test
    fun `growth needs eight healthy reports and remains bounded`() {
        val quality = controller()
        repeat(7) { report(quality, it.toLong(), it * 1_000L) }
        assertEquals(700_000, quality.bitRate(6_100))
        report(quality, 7, 7_000)
        assertEquals(1_200_000, quality.bitRate(7_100))
        for (i in 8..80) report(quality, i.toLong(), i * 1_000L)
        assertEquals(2_500_000, quality.bitRate(80_100))
    }

    @Test
    fun `missing feedback never increases quality and eventually reaches the floor`() {
        val quality = controller()
        quality.recordSent(1, 0)
        assertEquals(700_000, quality.bitRate(3_000))
        assertEquals(450_000, quality.bitRate(3_001))
        assertEquals(250_000, quality.bitRate(6_001))
        assertEquals(250_000, quality.bitRate(60_000))
    }

    @Test
    fun `stale duplicate unknown invalid and opposite direction feedback is ignored`() {
        val quality = controller()
        quality.recordSent(42, 0)
        val valid = Message.MirrorFeedback("android_to_mac", 42, 20, 0, 1_000)
        for (invalid in listOf(
            valid.copy(direction = "mac_to_android"),
            valid.copy(presentationTimeUs = 40),
            valid.copy(receivedFrames = 0),
            valid.copy(droppedFrames = 21),
            valid.copy(intervalMillis = 0),
        )) {
            assertFalse(quality.accept(invalid, 100))
        }
        assertTrue(quality.accept(valid, 100))
        assertFalse(quality.accept(valid, 200))
    }

    @Test
    fun `old stream cannot change a new session and history is bounded`() {
        val quality = controller()
        repeat(181) { quality.recordSent(it.toLong(), it.toLong()) }
        assertFalse(quality.accept(Message.MirrorFeedback("android_to_mac", 0, 20, 0, 1_000), 200))
        assertTrue(quality.accept(Message.MirrorFeedback("android_to_mac", 180, 20, 0, 1_000), 200))
        assertFalse(controller().accept(Message.MirrorFeedback("android_to_mac", 180, 20, 0, 1_000), 200))
    }

    @Test
    fun `local backpressure lowers quality and feedback window counts actual frames`() {
        val quality = controller()
        quality.congested(0)
        assertEquals(450_000, quality.bitRate(0))
        val window = MirrorFeedbackWindow("android_to_mac")
        assertEquals(null, window.receive(1, 0, 0))
        assertEquals(
            Message.MirrorFeedback("android_to_mac", 2, 2, 1, 1_000),
            window.receive(2, 1, 1_000),
        )
    }

    private fun controller() = AdaptiveMirrorQuality("android_to_mac", 700_000, 2_500_000)

    private fun report(
        quality: AdaptiveMirrorQuality,
        pts: Long,
        now: Long,
        loss: Int = 0,
        age: Long = 100,
    ) {
        quality.recordSent(pts, now)
        assertTrue(quality.accept(Message.MirrorFeedback("android_to_mac", pts, 20, loss, 1_000), now + age))
    }
}
