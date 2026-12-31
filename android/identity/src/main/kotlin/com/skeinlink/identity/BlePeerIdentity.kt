package com.skeinlink.identity

import android.content.Context
import android.util.Base64
import com.skeinlink.core.crypto.X25519_KEY_SIZE_BYTES

private const val PREFS_NAME = "skeinlink_ble_peer_identity"
private const val MAC_PUBLIC_KEY_PREF = "mac_x25519_public_key_b64"

class BlePeerIdentityMismatch : SecurityException("Mac BLE identity does not match the enrolled key")

class BlePeerIdentityStoreFailure(
    message: String,
) : IllegalStateException(message)

internal enum class BlePeerIdentityDecision {
    ENROLL,
    MATCH,
    REJECT,
}

internal fun decideBlePeerIdentity(
    pinned: ByteArray?,
    presented: ByteArray,
): BlePeerIdentityDecision {
    require(presented.size == X25519_KEY_SIZE_BYTES) {
        "BLE peer key must be $X25519_KEY_SIZE_BYTES bytes, was ${presented.size}"
    }
    if (pinned == null) return BlePeerIdentityDecision.ENROLL
    require(pinned.size == X25519_KEY_SIZE_BYTES) { "Stored BLE peer identity is corrupt" }
    return if (pinned.contentEquals(presented)) {
        BlePeerIdentityDecision.MATCH
    } else {
        BlePeerIdentityDecision.REJECT
    }
}

object BlePeerIdentity {
    @Synchronized
    fun pinnedPublicKey(context: Context): ByteArray? =
        context.applicationContext
            .getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
            .getString(MAC_PUBLIC_KEY_PREF, null)
            ?.let { Base64.decode(it, Base64.NO_WRAP) }

    @Synchronized
    fun verifyOrEnroll(
        context: Context,
        presented: ByteArray,
    ) {
        val prefs = context.applicationContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        val pinned =
            prefs.getString(MAC_PUBLIC_KEY_PREF, null)?.let { encoded ->
                Base64.decode(encoded, Base64.NO_WRAP)
            }
        when (decideBlePeerIdentity(pinned, presented)) {
            BlePeerIdentityDecision.ENROLL -> {
                val saved =
                    prefs
                        .edit()
                        .putString(
                            MAC_PUBLIC_KEY_PREF,
                            Base64.encodeToString(presented, Base64.NO_WRAP),
                        ).commit()
                if (!saved) throw BlePeerIdentityStoreFailure("Could not persist Mac BLE identity")
            }
            BlePeerIdentityDecision.MATCH -> Unit
            BlePeerIdentityDecision.REJECT -> throw BlePeerIdentityMismatch()
        }
    }

    @Synchronized
    fun clear(context: Context) {
        val cleared =
            context.applicationContext
                .getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
                .edit()
                .remove(MAC_PUBLIC_KEY_PREF)
                .commit()
        if (!cleared) throw BlePeerIdentityStoreFailure("Could not clear Mac BLE identity")
    }
}
