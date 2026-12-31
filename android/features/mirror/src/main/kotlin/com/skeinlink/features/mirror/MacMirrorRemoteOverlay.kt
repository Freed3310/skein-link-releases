package com.skeinlink.features.mirror

import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.features.control.MacRemoteControlEvents
import com.skeinlink.features.control.MacRemoteControlPanel

@Composable
internal fun BoxScope.FullscreenRemotePanel(streaming: Boolean) {
    val accessGranted by MacRemoteControlEvents.accessGranted.collectAsStateWithLifecycle()
    val accessError by MacRemoteControlEvents.accessError.collectAsStateWithLifecycle()
    MacRemoteControlPanel(
        available = streaming,
        accessGranted = accessGranted,
        accessError = accessError,
        onProbe = MacRemoteControlEvents::probe,
        onCommand = { command ->
            MacRemoteControlEvents.send(
                action = command.action,
                modifierMask = command.modifierMask,
                deltaX = command.deltaX,
                deltaY = command.deltaY,
                text = command.text,
            )
        },
        modifier =
            Modifier
                .align(Alignment.CenterEnd)
                .fillMaxWidth(0.42f)
                .widthIn(max = 440.dp)
                .fillMaxHeight()
                .padding(top = 72.dp, end = 16.dp, bottom = 16.dp),
    )
}
