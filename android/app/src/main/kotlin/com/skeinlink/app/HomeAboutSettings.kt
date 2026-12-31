package com.skeinlink.app

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.design.BrandMark
import com.skeinlink.design.SkeinLinkButton

@Composable
internal fun HomeAboutSettings(modifier: Modifier = Modifier) {
    var showLicenses by rememberSaveable { mutableStateOf(false) }
    if (showLicenses) LicenseDialog { showLicenses = false }
    val updates = AppUpdateStore.shared
    val status by updates.state.collectAsStateWithLifecycle()
    val context = LocalContext.current
    Column(
        modifier.fillMaxWidth().padding(vertical = 28.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        BrandMark(size = 64.dp)
        Text("Skein Link", fontSize = 18.sp, fontWeight = FontWeight.SemiBold)
        Text(
            stringResource(R.string.settings_about_version, BuildConfig.VERSION_NAME),
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            fontSize = 12.sp,
        )
        Column(
            Modifier.widthIn(max = 320.dp).fillMaxWidth().padding(top = 8.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            SkeinLinkButton(updates::checkManually, enabled = !status.checkingManually) {
                val label = if (status.checkingManually) R.string.updates_checking else R.string.updates_check
                Text(stringResource(label), textAlign = TextAlign.Center)
            }
            SkeinLinkButton({ showLicenses = true }, secondary = true) {
                Text(stringResource(R.string.about_licenses))
            }
            SkeinLinkButton({ context.openGitHubPage(APP_RELEASES_PAGE) }, secondary = true) {
                Text(stringResource(R.string.updates_github_releases), textAlign = TextAlign.Center)
            }
        }
    }
}
