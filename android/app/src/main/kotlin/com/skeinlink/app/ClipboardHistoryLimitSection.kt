package com.skeinlink.app

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.features.clipboard.history.ALLOWED_HISTORY_LIMITS
import com.skeinlink.features.clipboard.history.ClipboardHistoryRepository
import com.skeinlink.features.clipboard.history.DEFAULT_HISTORY_LIMIT
import kotlinx.coroutines.launch

@Composable
internal fun ClipboardHistoryLimitSection() {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val namespace by ClipboardHistoryRepository.selectedNamespace.collectAsStateWithLifecycle()
    val repository = remember(namespace) { ClipboardHistoryRepository.getInstance(context, namespace) }
    val selectedLimit by repository.limit.collectAsStateWithLifecycle(initialValue = DEFAULT_HISTORY_LIMIT)

    SettingsSection(stringResource(R.string.settings_clipboard_history_section)) {
        SettingsChoiceRow(
            stringResource(R.string.settings_clipboard_history_label),
            selectedLimit,
            ALLOWED_HISTORY_LIMITS.map { it to it.toString() },
        ) { limit -> scope.launch { repository.setLimit(limit) } }
        Column(modifier = Modifier.padding(start = 14.dp, end = 14.dp, bottom = 14.dp)) {
            Text(
                stringResource(R.string.settings_clipboard_history_hint),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}
