package com.skeinlink.app

import androidx.activity.compose.LocalActivity
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.design.AppThemeChoice
import com.skeinlink.design.skeinLinkHeadingInset
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle

@Composable
internal fun DeviceCard(
    device: DeviceInfo,
    connectionState: ConnectionState,
    onUnpair: () -> Unit,
) {
    HomeSurface(Modifier.fillMaxWidth(), radius = 18) {
        BoxWithConstraints(Modifier.fillMaxWidth().padding(14.dp)) {
            val stackedLayout = maxWidth < 360.dp || LocalDensity.current.fontScale > 1.15f
            Column(
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(14.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Surface(
                        modifier = Modifier.size(44.dp),
                        shape = RoundedCornerShape(14.dp),
                        color = MaterialTheme.colorScheme.surfaceContainerHigh,
                    ) {
                        Column(
                            modifier = Modifier.fillMaxSize(),
                            verticalArrangement = Arrangement.Center,
                            horizontalAlignment = Alignment.CenterHorizontally,
                        ) {
                            Icon(
                                imageVector = HomeIcons.Laptop,
                                contentDescription = null,
                                tint = MaterialTheme.colorScheme.onSurfaceVariant,
                                modifier = Modifier.size(24.dp),
                            )
                        }
                    }
                    Column(modifier = Modifier.weight(1f)) {
                        Text(device.name, style = MaterialTheme.typography.titleMedium)
                        Text(
                            stringResource(
                                R.string.settings_device_status,
                                formatPairedDate(device.pairedAt),
                                connectionState.label(),
                            ),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                    if (!stackedLayout) UnpairButton(onUnpair)
                }
                if (stackedLayout) {
                    UnpairButton(onUnpair, modifier = Modifier.fillMaxWidth())
                }
            }
        }
    }
}

@Composable
private fun ConnectionState.label(): String =
    when (this) {
        ConnectionState.CONNECTED -> stringResource(R.string.settings_status_connected)
        ConnectionState.CONNECTING -> stringResource(R.string.settings_status_connecting)
        ConnectionState.DISCONNECTED -> stringResource(R.string.settings_status_disconnected)
    }

private fun formatPairedDate(epochMillis: Long): String =
    DateTimeFormatter
        .ofLocalizedDate(FormatStyle.MEDIUM)
        .withZone(ZoneId.systemDefault())
        .format(Instant.ofEpochMilli(epochMillis))

@Composable
internal fun AppearanceSection() {
    val context = LocalContext.current
    val choice by ThemeStore.choice.collectAsStateWithLifecycle()

    SettingsSection(stringResource(R.string.settings_appearance_section)) {
        SettingsChoiceRow(
            stringResource(R.string.settings_appearance_label),
            choice,
            listOf(
                AppThemeChoice.LIGHT to stringResource(R.string.settings_appearance_light),
                AppThemeChoice.DARK to stringResource(R.string.settings_appearance_dark),
                AppThemeChoice.SYSTEM to stringResource(R.string.settings_appearance_system),
            ),
        ) { ThemeStore.set(context, it) }
        Text(
            stringResource(R.string.settings_appearance_system_hint),
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.padding(start = 14.dp, end = 14.dp, bottom = 14.dp),
        )
        HomeSeparator()
        ConnectionNotificationToggle()
    }
}

@Composable
private fun ConnectionNotificationToggle() {
    val context = LocalContext.current
    var enabled by rememberSaveable { mutableStateOf(context.connectionNotificationEnabled()) }
    LifecycleResumeEffect(context) {
        val current = context.connectionNotificationEnabled()
        if (current && !enabled) ConnectionService.restoreConnectionNotification()
        enabled = current
        onPauseOrDispose { }
    }
    SettingsToggleRow(
        title = stringResource(R.string.connection_notification_toggle),
        checked = enabled,
        onCheckedChange = { context.startActivity(context.connectionNotificationSettings()) },
        hint = stringResource(R.string.connection_notification_hint),
    )
}

@Composable
internal fun LanguageSection() {
    val context = LocalContext.current
    val activity = LocalActivity.current
    var selected by remember { mutableStateOf(AppLanguageStore.get(context)) }

    fun select(language: AppLanguage) {
        if (language == selected) return
        selected = language
        AppLanguageStore.set(context, language)
        activity?.recreate()
    }

    SettingsSection(stringResource(R.string.settings_language_section)) {
        SettingsChoiceRow(
            stringResource(R.string.settings_language_label),
            selected,
            listOf(
                AppLanguage.RUSSIAN to stringResource(R.string.settings_language_russian),
                AppLanguage.ENGLISH to stringResource(R.string.settings_language_english),
                AppLanguage.SYSTEM to stringResource(R.string.settings_language_system),
            ),
        ) { select(it) }
        Text(
            stringResource(R.string.settings_language_system_hint),
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.padding(start = 14.dp, end = 14.dp, bottom = 14.dp),
        )
    }
}

@Composable
internal fun SettingsSection(
    title: String,
    content: @Composable ColumnScope.() -> Unit,
) {
    Column(verticalArrangement = Arrangement.spacedBy(9.dp)) {
        Text(
            title,
            fontSize = 11.sp,
            lineHeight = 18.sp,
            fontWeight = FontWeight.SemiBold,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.skeinLinkHeadingInset(),
        )
        HomeSurface(Modifier.fillMaxWidth(), radius = 18) {
            Column(Modifier.fillMaxWidth(), content = content)
        }
    }
}
