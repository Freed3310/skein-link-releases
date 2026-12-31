package com.skeinlink.app

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.abs

class HomeNavigationMotionTest {
    @Test
    fun `outside playback all icons are at rest including nonfinite time`() {
        val times = listOf(-1f, 0f, 780f, 10_000f, Float.NaN, Float.POSITIVE_INFINITY, Float.NEGATIVE_INFINITY)
        HomeTab.entries.forEach { tab ->
            times.forEach { assertEquals(HomeNavigationMotion.Rest, HomeNavigationMotion.sample(tab, it)) }
        }
    }

    @Test
    fun `all sampled frames stay finite bounded and settle before playback stops`() {
        HomeTab.entries.forEach { tab ->
            for (millis in 0..780) {
                val pose = HomeNavigationMotion.sample(tab, millis.toFloat())
                val values =
                    listOf(pose.scaleX, pose.scaleY, pose.offsetY, pose.rotation, pose.lipOffset, pose.lipScale) +
                        pose.dotOffsets
                assertTrue(values.all { it.isFinite() })
                assertTrue(pose.scaleX in .83f..1.12f)
                assertTrue(pose.scaleY in .83f..1.12f)
                assertTrue(abs(pose.offsetY) <= 4f)
                assertTrue(abs(pose.rotation) <= 8f)
                assertTrue(abs(pose.lipOffset) <= 2f)
                assertTrue(pose.dotOffsets.all { abs(it) <= 3f })
            }
            assertEquals(HomeNavigationMotion.Rest, HomeNavigationMotion.sample(tab, 750f))
        }
    }

    @Test
    fun `more dots start in sequence and the first settles while the last still moves`() {
        val early = HomeNavigationMotion.sample(HomeTab.MORE, 80f).dotOffsets
        assertTrue(early[0] < 0f)
        assertEquals(0f, early[1])
        assertEquals(0f, early[2])
        val later = HomeNavigationMotion.sample(HomeTab.MORE, 420f).dotOffsets
        assertEquals(0f, later[0])
        assertTrue(later[2] != 0f)
    }

    @Test
    fun `approved Mac peaks retain timing and only the intended parts move`() {
        val home = HomeNavigationMotion.sample(HomeTab.HOME, 80f)
        assertEquals(1.12f, home.scaleX, .0001f)
        assertEquals(.83f, home.scaleY, .0001f)
        assertEquals(1f, home.offsetY, .0001f)
        assertEquals(8f, HomeNavigationMotion.sample(HomeTab.CLIPBOARD, 150f).rotation, .0001f)
        val folder = HomeNavigationMotion.sample(HomeTab.FILES, 180f)
        assertEquals(2f, folder.lipOffset, .0001f)
        assertEquals(1.06f, folder.lipScale, .0001f)
        assertEquals(0f, folder.offsetY)
        assertEquals(1f, folder.scaleX)
        assertEquals(1f, folder.scaleY)
        assertEquals(0f, folder.rotation)
    }
}
