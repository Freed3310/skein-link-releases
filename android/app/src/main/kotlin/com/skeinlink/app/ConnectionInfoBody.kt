package com.skeinlink.app

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import com.skeinlink.design.SkeinLinkColors
import com.skeinlink.design.skeinLinkHeadingInset
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive

@Composable
internal fun ConnectionInfoBody(modifier: Modifier) {
    val context = LocalContext.current
    val lifecycleOwner = LocalLifecycleOwner.current
    val diagnostics by produceState(readConnectionDiagnostics(context), context, lifecycleOwner) {
        lifecycleOwner.lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
            while (isActive) {
                value = readConnectionDiagnostics(context)
                delay(1_000)
            }
        }
    }
    Column(
        modifier = modifier.skeinLinkHeadingInset().verticalScroll(rememberScrollState()),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Text(
            stringResource(R.string.connection_info_summary),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        val issues = diagnostics.issues
        issues.forEach { issue ->
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text(
                    stringResource(issue.title),
                    style = MaterialTheme.typography.titleSmall,
                    color = SkeinLinkColors.BrandInk,
                )
                Text(peerAwareString(issue.detail), style = MaterialTheme.typography.bodyMedium)
                Text(
                    peerAwareString(issue.solution),
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
        if (issues.isEmpty()) {
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            Text(stringResource(R.string.connection_info_help_title), style = MaterialTheme.typography.titleSmall)
            Text(
                stringResource(R.string.connection_info_help),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}
