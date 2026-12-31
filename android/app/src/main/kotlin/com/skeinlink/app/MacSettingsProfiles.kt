package com.skeinlink.app

import android.content.Context
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import java.io.IOException
import java.util.Base64

internal class MacSettingsProfiles(
    context: Context,
    private val peerSettings: PeerSettingsCoordinator,
    private val personalData: PersonalDataSettingsStore,
) {
    private val preferences = context.getSharedPreferences("mac_settings_profiles", Context.MODE_PRIVATE)

    suspend fun saveBeforeSelection(
        previousId: String?,
        newDevice: DeviceInfo?,
    ) {
        val snapshot = peerSettings.outgoingMessage()
        val personal = personalData.settings.value
        persist {
            listOfNotNull(previousId, newDevice?.id).forEach { id ->
                val profile = if (newDevice?.id == id) snapshot.forNewDesktop(newDevice.pairedAt) else snapshot
                putString("settings/$id", Base64.getEncoder().encodeToString(MessageCodec.encode(profile)))
                putBoolean("contacts/$id", personal.contactsEnabled)
                putBoolean("messages/$id", personal.messagesEnabled)
                putBoolean("calls/$id", personal.callsEnabled)
            }
        }
    }

    suspend fun project(id: String) {
        if (preferences.getString("projected", null) == id) return
        preferences.getString("settings/$id", null)?.let { encoded ->
            val message = MessageCodec.decode(Base64.getDecoder().decode(encoded)) as Message.SyncSettings
            peerSettings.restoreProfile(message)
            personalData.setContactsEnabled(preferences.getBoolean("contacts/$id", false))
            personalData.setMessagesEnabled(preferences.getBoolean("messages/$id", false))
            personalData.setCallsEnabled(preferences.getBoolean("calls/$id", false))
        }
        persist { putString("projected", id) }
    }

    fun forget(id: String) =
        persist {
            remove("settings/$id")
            remove("contacts/$id")
            remove("messages/$id")
            remove("calls/$id")
            if (preferences.getString("projected", null) == id) remove("projected")
        }

    private fun persist(change: android.content.SharedPreferences.Editor.() -> Unit) {
        if (!preferences.edit().apply(change).commit()) throw IOException("Could not persist Mac settings")
    }
}

internal fun Message.SyncSettings.forNewDesktop(pairedAt: Long): Message.SyncSettings =
    copy(
        oneTimeCodeEnabled = false,
        mediaImportSince = if (mediaImportMode == MediaImportMode.NEW.wireValue) pairedAt else mediaImportSince,
    )
