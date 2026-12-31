package com.skeinlink.app

import android.content.Context
import android.content.pm.PackageManager
import androidx.core.content.ContextCompat

internal fun hasPersonalPermission(
    context: Context,
    permission: String,
): Boolean = ContextCompat.checkSelfPermission(context, permission) == PackageManager.PERMISSION_GRANTED

internal fun requirePersonalPermission(
    context: Context,
    permission: String,
) = check(hasPersonalPermission(context, permission)) { "permission_required" }
