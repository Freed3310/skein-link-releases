package com.skeinlink.app

import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

@Composable
internal fun UnpairButton(
    onUnpair: () -> Unit,
    modifier: Modifier = Modifier,
) {
    HomeSurface(modifier, radius = 11, transparent = true, onClick = onUnpair, contentAlignment = Alignment.Center) {
        Text(
            stringResource(R.string.home_unpair, activePeerLabel()),
            maxLines = 1,
            color = MaterialTheme.colorScheme.error,
            modifier = Modifier.heightIn(min = 48.dp).padding(horizontal = 12.dp, vertical = 14.dp),
            fontSize = 13.sp,
        )
    }
}
