package com.skeinlink.app

import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.IOException

@Composable
internal fun LicenseDialog(onClose: () -> Unit) {
    val context = LocalContext.current
    val assets = context.assets
    val documents =
        remember(assets) {
            listOf("NOTICE", "LICENSE", "EXCEPTION.txt") +
                assets
                    .list("legal")
                    .orEmpty()
                    .filter { it.endsWith(".txt") && it != "EXCEPTION.txt" }
                    .sorted()
        }
    var selected by rememberSaveable { mutableStateOf<String?>(null) }
    val name = selected
    val back = { if (name == null) onClose() else selected = null }
    AlertDialog(
        onDismissRequest = back,
        title = { Text(name ?: stringResource(R.string.about_licenses)) },
        text = {
            if (name == null) {
                LazyColumn(Modifier.heightIn(max = 400.dp)) {
                    item {
                        TextButton({ context.openGitHubPage(APP_RELEASE_REPOSITORY) }) {
                            Text(stringResource(R.string.about_source))
                        }
                    }
                    items(documents) { file ->
                        TextButton({ selected = file }, Modifier.fillMaxWidth()) {
                            Text(file, Modifier.fillMaxWidth())
                        }
                    }
                }
            } else {
                val error = stringResource(R.string.about_license_error)
                val lines by produceState(emptyList<String>(), name) {
                    value =
                        withContext(Dispatchers.IO) {
                            try {
                                assets.open("legal/$name").bufferedReader().use { it.readLines() }
                            } catch (_: IOException) {
                                listOf(error)
                            }
                        }
                }
                SelectionContainer {
                    LazyColumn(Modifier.heightIn(max = 400.dp)) {
                        items(lines) { Text(it, style = MaterialTheme.typography.bodySmall) }
                    }
                }
            }
        },
        confirmButton = { TextButton(onClose) { Text(stringResource(android.R.string.ok)) } },
        dismissButton = {
            if (name != null) {
                TextButton(back) { Text(stringResource(R.string.about_licenses)) }
            }
        },
    )
}
