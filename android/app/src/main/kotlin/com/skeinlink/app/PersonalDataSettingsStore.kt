package com.skeinlink.app

import android.content.Context
import android.content.SharedPreferences
import androidx.core.content.edit
import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow

data class PersonalDataSettings(
    val contactsEnabled: Boolean = false,
    val messagesEnabled: Boolean = false,
    val callsEnabled: Boolean = false,
)

class PersonalDataSettingsStore private constructor(
    private val preferences: SharedPreferences,
    private val onCallsDisabled: () -> Unit,
) {
    private val mutable = MutableStateFlow(load())
    val settings: StateFlow<PersonalDataSettings> = mutable

    fun setContactsEnabled(enabled: Boolean) = update(mutable.value.copy(contactsEnabled = enabled))

    fun setMessagesEnabled(enabled: Boolean) = update(mutable.value.copy(messagesEnabled = enabled))

    fun setCallsEnabled(enabled: Boolean) {
        update(mutable.value.copy(callsEnabled = enabled))
        if (!enabled) {
            onCallsDisabled()
        }
    }

    private fun update(value: PersonalDataSettings) {
        preferences.edit {
            putBoolean(CONTACTS, value.contactsEnabled)
            putBoolean(MESSAGES, value.messagesEnabled)
            putBoolean(CALLS, value.callsEnabled)
        }
        mutable.value = value
    }

    private fun load() =
        PersonalDataSettings(
            contactsEnabled = preferences.getBoolean(CONTACTS, false),
            messagesEnabled = preferences.getBoolean(MESSAGES, false),
            callsEnabled = preferences.getBoolean(CALLS, false),
        )

    companion object {
        private const val PREFS = "personal_data_settings"
        private const val CONTACTS = "contacts_enabled"
        private const val MESSAGES = "messages_enabled"
        private const val CALLS = "calls_enabled"

        @Volatile private var instance: PersonalDataSettingsStore? = null

        fun getInstance(context: Context): PersonalDataSettingsStore =
            instance ?: synchronized(this) {
                instance ?: create(context.applicationContext).also { instance = it }
            }

        private fun create(context: Context) =
            PersonalDataSettingsStore(
                preferences = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE),
                onCallsDisabled = {
                    PersonalDataEvents.rememberCallState(context, Message.CallState(state = "idle"))
                },
            )
    }
}
