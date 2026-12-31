package com.skeinlink.features.files

import androidx.compose.runtime.Composable
import androidx.compose.ui.res.stringResource

@Composable
fun fileTransferStatus(transfer: FileTransferItem): String =
    stringResource(
        when (transfer.state) {
            FileTransferState.PREPARING -> R.string.files_preparing
            FileTransferState.WAITING -> R.string.files_waiting_connection
            FileTransferState.QUEUED -> R.string.files_notification_queued
            FileTransferState.PAUSED -> R.string.files_notification_paused
            FileTransferState.CANCELLED -> R.string.files_cancelled
            FileTransferState.FAILED -> R.string.files_failure_unknown
            FileTransferState.IN_PROGRESS ->
                if (transfer.direction == FileTransferDirection.SENT) {
                    R.string.files_notification_sending
                } else {
                    R.string.files_notification_receiving
                }
            FileTransferState.COMPLETED ->
                if (transfer.direction == FileTransferDirection.SENT) {
                    R.string.files_status_sent
                } else {
                    R.string.files_status_received
                }
        },
    )

@Composable
fun fileTransferFailure(transfer: FileTransferItem): String = failureText(transfer.error)

fun fileTransferSize(transfer: FileTransferItem): String = formatFileSize(transfer.sizeBytes)
