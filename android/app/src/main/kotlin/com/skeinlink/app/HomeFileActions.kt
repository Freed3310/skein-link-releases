package com.skeinlink.app

import com.skeinlink.features.files.FileTransferItem

internal class HomeFileActions(
    val open: (FileTransferItem) -> Unit,
    val pause: (String) -> Unit,
    val resume: (String) -> Unit,
    val cancel: (String) -> Unit,
    val clear: () -> Unit,
)
