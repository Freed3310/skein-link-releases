package com.skeinlink.features.pairing

import android.content.Context
import com.skeinlink.core.pairing.LanPairingPreparation
import com.skeinlink.core.pairing.LanPeerCheck
import com.skeinlink.core.pairing.PairingPayload
import com.skeinlink.identity.AndroidClientIdentity
import com.skeinlink.identity.BleStaticIdentity
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

class AdditionalMacEnrollment(
    context: Context,
) {
    private val context = context.applicationContext
    private val check = LanPeerCheck(AndroidClientIdentity::keyManagers)

    internal suspend fun prepare(payload: PairingPayload): LanPairingPreparation {
        val key = withContext(Dispatchers.IO) { BleStaticIdentity.getOrCreate(context).publicKeyRaw }
        return check.prepare(payload, key)
    }

    suspend fun abort(payload: PairingPayload) {
        check.abortPreparation(payload)
    }
}
