package com.skeinlink.app

import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.widget.Toast
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.SystemUpdate
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.core.net.toUri
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.design.SkeinLinkButton

@Composable
internal fun AppUpdateDialog() {
    val updates = AppUpdateStore.shared
    val state by updates.state.collectAsStateWithLifecycle()
    val notice = state.notice ?: return
    val context = LocalContext.current

    Dialog(
        onDismissRequest = updates::dismissNotice,
        properties = DialogProperties(usePlatformDefaultWidth = false),
    ) {
        HomeDesignTheme {
            AppUpdateDialogContent(notice, updates::dismissNotice) { url ->
                context.openGitHubPage(url)
                updates.dismissNotice()
            }
        }
    }
}

@Composable
private fun AppUpdateDialogContent(
    notice: AppUpdateResult,
    dismiss: () -> Unit,
    openRelease: (String) -> Unit,
) {
    Surface(
        modifier = Modifier.widthIn(max = 376.dp).fillMaxWidth().padding(20.dp),
        shape = RoundedCornerShape(24.dp),
        color = MaterialTheme.colorScheme.surface,
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant),
    ) {
        Column(
            Modifier.verticalScroll(rememberScrollState()).padding(20.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Icon(Icons.Outlined.SystemUpdate, null, Modifier.size(28.dp), tint = MaterialTheme.colorScheme.primary)
            Text(
                stringResource(notice.titleResource()),
                style = MaterialTheme.typography.titleLarge,
                textAlign = TextAlign.Center,
            )
            Text(
                notice.message(),
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                style = MaterialTheme.typography.bodyMedium,
                textAlign = TextAlign.Center,
            )
            if (notice is AppUpdateResult.Available) {
                UpdateAction(R.string.updates_open_release, Modifier.padding(top = 6.dp)) { openRelease(notice.url) }
                UpdateAction(R.string.updates_later, secondary = true, onClick = dismiss)
            } else if (notice is AppUpdateResult.RateLimited) {
                UpdateAction(R.string.updates_github_releases, Modifier.padding(top = 6.dp)) {
                    openRelease(APP_RELEASES_PAGE)
                }
                UpdateAction(R.string.updates_later, secondary = true, onClick = dismiss)
            } else {
                UpdateAction(R.string.updates_ok, Modifier.padding(top = 6.dp), onClick = dismiss)
            }
        }
    }
}

@Composable
private fun UpdateAction(
    title: Int,
    modifier: Modifier = Modifier,
    secondary: Boolean = false,
    onClick: () -> Unit,
) {
    SkeinLinkButton(onClick, modifier.fillMaxWidth(), secondary = secondary) {
        Text(stringResource(title), textAlign = TextAlign.Center)
    }
}

@Composable
internal fun AppUpdateBanner(modifier: Modifier = Modifier) {
    val state by AppUpdateStore.shared.state.collectAsStateWithLifecycle()
    val context = LocalContext.current
    AnimatedVisibility(visible = state.available != null) {
        val release = state.available ?: return@AnimatedVisibility
        Column(modifier) {
            HomeList {
                HomeActionRow(
                    Icons.Outlined.SystemUpdate,
                    R.string.updates_available,
                    stringResource(R.string.updates_available_body, release.version),
                ) { context.openGitHubPage(release.url) }
            }
        }
    }
}

private fun AppUpdateResult.titleResource(): Int =
    when (this) {
        is AppUpdateResult.Available -> R.string.updates_available
        AppUpdateResult.Unavailable, is AppUpdateResult.RateLimited -> R.string.updates_error
        else -> R.string.updates_no_new_version
    }

@Composable
private fun AppUpdateResult.message(): String =
    when (this) {
        is AppUpdateResult.Available -> stringResource(R.string.updates_available_body, version)
        AppUpdateResult.UpToDate -> stringResource(R.string.updates_up_to_date_body)
        AppUpdateResult.NoPublishedRelease -> stringResource(R.string.updates_no_published_body)
        is AppUpdateResult.RateLimited -> stringResource(R.string.updates_rate_limited)
        AppUpdateResult.Unavailable -> stringResource(R.string.updates_error_body)
    }

internal fun Context.openGitHubPage(url: String) {
    try {
        startActivity(Intent(Intent.ACTION_VIEW, url.toUri()))
    } catch (_: ActivityNotFoundException) {
        Toast.makeText(this, R.string.updates_open_error, Toast.LENGTH_SHORT).show()
    }
}
