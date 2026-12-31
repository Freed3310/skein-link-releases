package com.skeinlink.features.mirror

import com.skeinlink.core.transport.TransportKind
import org.junit.Assert.assertEquals
import org.junit.Test

class MirrorEncodingProfileTest {
    @Test
    fun `cloud profile is bounded for latency while local transports keep full quality`() {
        assertEquals(
            MirrorEncodingProfile(maximumLongEdge = 1_280, frameRate = 20, bitRate = 700_000),
            mirrorEncodingProfile(TransportKind.CLOUD),
        )
        assertEquals(
            MirrorEncodingProfile(maximumLongEdge = 1_280, frameRate = 30, bitRate = 6_000_000),
            mirrorEncodingProfile(TransportKind.LAN),
        )
        assertEquals(mirrorEncodingProfile(TransportKind.CLOUD), mirrorEncodingProfile(null))
    }
}
