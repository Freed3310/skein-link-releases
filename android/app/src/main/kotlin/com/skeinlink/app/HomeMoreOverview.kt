package com.skeinlink.app

import androidx.compose.foundation.layout.Column
import androidx.compose.runtime.Composable
import androidx.compose.ui.res.stringResource
import com.skeinlink.design.SkeinLinkPageDescription
import com.skeinlink.design.SkeinLinkPageHeader

@Composable
internal fun HomeMoreOverview(
    deviceName: String,
    onSettings: () -> Unit,
    onPanel: (HomePanel) -> Unit,
) {
    Column {
        SkeinLinkPageHeader(stringResource(R.string.home_nav_more))
        SkeinLinkPageDescription(stringResource(R.string.home_more_description, activePeerLabel()))
        HomeList {
            HomeActionRow(HomeIcons.Laptop, stringResource(R.string.home_your_mac, activePeerLabel()), deviceName) {
                onPanel(HomePanel.DEVICE)
            }
            HomeSeparator()
            HomeActionRow(
                HomeIcons.Tools,
                R.string.home_tools_title,
                stringResource(R.string.home_more_tools_detail, activePeerLabel()),
            ) {
                onPanel(HomePanel.TOOLS)
            }
            HomeSeparator()
            HomeActionRow(HomeIcons.Sync, R.string.home_section_sync, R.string.home_more_sync_detail) {
                onPanel(HomePanel.SYNC)
            }
            HomeSeparator()
            HomeActionRow(HomeIcons.Settings, R.string.nav_settings, R.string.home_settings_detail, onSettings)
        }
    }
}
