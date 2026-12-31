package com.skeinlink.app

import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.skeinlink.design.skeinLinkHeadingInset

private data class HomeTool(
    val group: Int,
    val icon: ImageVector,
    val title: Int,
    val detail: Int,
    val panel: HomePanel?,
    val opensMirror: Boolean = false,
)

private val homeTools =
    listOf(
        HomeTool(
            R.string.home_tools_control,
            HomeIcons.Control,
            R.string.home_control_panel_title,
            R.string.home_tool_control_detail,
            HomePanel.CONTROL,
        ),
        HomeTool(
            R.string.home_tools_media,
            HomeIcons.Screen,
            R.string.home_tile_mirror_screen,
            R.string.home_tool_mirror_detail,
            null,
            opensMirror = true,
        ),
        HomeTool(
            R.string.home_tools_media,
            HomeIcons.Mic,
            R.string.home_phone_microphone,
            R.string.home_to_use_on_mac,
            HomePanel.MIC,
        ),
        HomeTool(
            R.string.home_tools_send,
            HomeIcons.Send,
            R.string.home_send_file,
            R.string.home_tool_send_detail,
            HomePanel.SEND,
        ),
        HomeTool(
            R.string.home_tools_setup,
            HomeIcons.Sync,
            R.string.home_section_sync,
            R.string.home_tool_sync_detail,
            HomePanel.SYNC,
        ),
        HomeTool(
            R.string.home_tools_setup,
            HomeIcons.Wifi,
            R.string.home_hotspot,
            R.string.home_tool_hotspot_detail,
            null,
        ),
    )

@Composable
internal fun HomeToolsPanel(
    sections: HomeSections,
    onPanel: (HomePanel) -> Unit,
    onHotspot: () -> Unit,
    onMirror: () -> Unit,
    modifier: Modifier = Modifier,
) {
    var query by rememberSaveable { mutableStateOf("") }
    val focusManager = LocalFocusManager.current
    val keyboard = LocalSoftwareKeyboardController.current
    Column(
        modifier.pointerInput(focusManager, keyboard) {
            detectTapGestures {
                focusManager.clearFocus()
                keyboard?.hide()
            }
        },
        verticalArrangement = Arrangement.spacedBy(15.dp),
    ) {
        HomePanelSearch(query, stringResource(R.string.home_find_tool)) { query = it }
        Column(
            Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(bottom = 26.dp),
            verticalArrangement = Arrangement.spacedBy(15.dp),
        ) {
            HomeToolGroups(query, sections) { tool ->
                focusManager.clearFocus()
                keyboard?.hide()
                if (tool.opensMirror) onMirror() else tool.panel?.let(onPanel) ?: onHotspot()
            }
        }
    }
}

@Composable
private fun HomeToolGroups(
    query: String,
    sections: HomeSections,
    onSelect: (HomeTool) -> Unit,
) {
    val filtered =
        homeTools.filter { tool ->
            val title = peerAwareString(tool.title)
            val detail = peerAwareString(tool.detail)
            title.contains(query.trim(), ignoreCase = true) || detail.contains(query.trim(), ignoreCase = true)
        }
    if (filtered.isEmpty()) {
        HomeNote(stringResource(R.string.home_no_tools))
    }
    filtered.groupBy { it.group }.forEach { (group, tools) ->
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(
                stringResource(group),
                modifier = Modifier.skeinLinkHeadingInset(),
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                fontSize = 11.sp,
                lineHeight = 18.sp,
                fontWeight = FontWeight.Medium,
            )
            HomeList {
                tools.forEachIndexed { index, tool ->
                    if (index > 0) HomeSeparator()
                    HomeActionRow(
                        tool.icon,
                        peerAwareString(tool.title),
                        if (tool.panel == HomePanel.MIC &&
                            sections.mediaItems.first().isOn
                        ) {
                            stringResource(R.string.home_mic_active, activePeerLabel())
                        } else {
                            peerAwareString(tool.detail)
                        },
                        inlineDirectionArrows = tool.opensMirror,
                    ) {
                        onSelect(tool)
                    }
                }
            }
        }
    }
}
