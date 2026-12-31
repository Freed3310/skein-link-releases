package com.skeinlink.app

import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp

@Composable
internal fun HomeSettingsPageBody(
    page: SettingsPage,
    onNotifications: () -> Unit,
    modifier: Modifier = Modifier,
    connectionHeader: @Composable () -> Unit = {},
    initialTarget: SettingsSectionTarget? = null,
) {
    val type = MaterialTheme.typography
    MaterialTheme(
        typography =
            type.copy(
                bodyLarge = type.bodyMedium.copy(fontSize = 14.sp, lineHeight = 20.sp),
                titleMedium =
                    type.titleMedium.copy(
                        fontSize = 14.sp,
                        lineHeight = 20.sp,
                        fontWeight = FontWeight.SemiBold,
                    ),
            ),
    ) {
        SettingsDetailScreen(
            page = page,
            initialTarget = initialTarget,
            onNotificationsClick = onNotifications,
            modifier = modifier,
            connectionHeader = connectionHeader,
        )
    }
}
