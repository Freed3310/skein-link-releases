package com.skeinlink.app

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Column
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle

@Composable
internal fun PersonalDataSettingsSection() {
    val context = LocalContext.current
    val store = remember { PersonalDataSettingsStore.getInstance(context) }
    val settings by store.settings.collectAsStateWithLifecycle()
    var permissionsEpoch by remember { mutableIntStateOf(0) }
    val refresh: () -> Unit = { permissionsEpoch += 1 }
    ObserveResume(refresh)
    val contactsGranted = remember(permissionsEpoch) { hasPermissions(context, CONTACT_PERMISSIONS) }
    val messagesGranted = remember(permissionsEpoch) { hasPermissions(context, MESSAGE_PERMISSIONS) }
    val callsGranted = remember(permissionsEpoch) { hasPermissions(context, CALL_PERMISSIONS) }
    val contactsLauncher = permissionLauncher(CONTACT_PERMISSIONS, refresh)
    val messagesLauncher = permissionLauncher(MESSAGE_PERMISSIONS, refresh)
    val callsLauncher = permissionLauncher(CALL_PERMISSIONS, refresh)

    SettingsSection(stringResource(R.string.settings_personal_data_section)) {
        ContactsSetting(store, settings.contactsEnabled, contactsGranted, contactsLauncher)
        HomeSeparator()
        MessagesSetting(store, settings.messagesEnabled, messagesGranted, messagesLauncher)
        HomeSeparator()
        CallsSetting(store, settings.callsEnabled, callsGranted, callsLauncher)
    }
}

@Composable
private fun ContactsSetting(
    store: PersonalDataSettingsStore,
    enabled: Boolean,
    granted: Boolean,
    requestPermission: () -> Unit,
) = PersonalDataRow(
    title = stringResource(R.string.settings_personal_contacts),
    subtitle = stringResource(R.string.settings_personal_contacts_hint, activePeerLabel()),
    enabled = enabled,
    permissionsGranted = granted,
    onToggle = {
        store.setContactsEnabled(it)
        if (it && !granted) requestPermission()
    },
    onGrant = requestPermission,
)

@Composable
private fun MessagesSetting(
    store: PersonalDataSettingsStore,
    enabled: Boolean,
    granted: Boolean,
    requestPermission: () -> Unit,
) = PersonalDataRow(
    title = stringResource(R.string.settings_personal_messages),
    subtitle = stringResource(R.string.settings_personal_messages_hint, activePeerLabel()),
    enabled = enabled,
    permissionsGranted = granted,
    onToggle = {
        store.setMessagesEnabled(it)
        if (it && !granted) requestPermission()
    },
    onGrant = requestPermission,
)

@Composable
private fun CallsSetting(
    store: PersonalDataSettingsStore,
    enabled: Boolean,
    granted: Boolean,
    requestPermission: () -> Unit,
) = PersonalDataRow(
    title = stringResource(R.string.settings_personal_calls),
    subtitle = stringResource(R.string.settings_personal_calls_hint, activePeerLabel()),
    enabled = enabled,
    permissionsGranted = granted,
    onToggle = {
        store.setCallsEnabled(it)
        if (it && !granted) requestPermission()
    },
    onGrant = requestPermission,
)

@Composable
private fun permissionLauncher(
    permissions: Array<String>,
    onResult: () -> Unit,
): () -> Unit {
    val launcher =
        rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { onResult() }
    return { launcher.launch(permissions) }
}

@Composable
private fun ObserveResume(onResume: () -> Unit) {
    val owner = LocalLifecycleOwner.current
    DisposableEffect(owner) {
        val observer =
            LifecycleEventObserver { _, event ->
                if (event == Lifecycle.Event.ON_RESUME) onResume()
            }
        owner.lifecycle.addObserver(observer)
        onDispose { owner.lifecycle.removeObserver(observer) }
    }
}

@Composable
private fun PersonalDataRow(
    title: String,
    subtitle: String,
    enabled: Boolean,
    permissionsGranted: Boolean,
    onToggle: (Boolean) -> Unit,
    onGrant: () -> Unit,
) {
    Column {
        SettingsToggleRow(title, enabled, onToggle, hint = subtitle)
        if (enabled && !permissionsGranted) {
            SettingsTextAction(
                stringResource(R.string.settings_personal_permission_needed) + " · " +
                    stringResource(R.string.settings_personal_grant),
                onGrant,
                color = MaterialTheme.colorScheme.error,
            )
        }
    }
}

private fun hasPermissions(
    context: Context,
    permissions: Array<String>,
) = permissions.all { ContextCompat.checkSelfPermission(context, it) == PackageManager.PERMISSION_GRANTED }

private val CONTACT_PERMISSIONS =
    arrayOf(Manifest.permission.READ_CONTACTS, Manifest.permission.WRITE_CONTACTS)
private val MESSAGE_PERMISSIONS =
    arrayOf(Manifest.permission.READ_SMS, Manifest.permission.SEND_SMS, Manifest.permission.RECEIVE_SMS)
private val CALL_PERMISSIONS =
    arrayOf(
        Manifest.permission.READ_PHONE_STATE,
        Manifest.permission.READ_CALL_LOG,
        Manifest.permission.ANSWER_PHONE_CALLS,
        Manifest.permission.CALL_PHONE,
    )
