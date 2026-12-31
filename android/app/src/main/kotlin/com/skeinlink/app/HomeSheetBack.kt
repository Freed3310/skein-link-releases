package com.skeinlink.app

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp

@Composable
internal fun HomeSheetBack(
    title: String,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
) {
    HomeSurface(modifier.offset(x = (-12).dp), radius = 12, bordered = false, transparent = true, onClick = onBack) {
        Row(
            Modifier.padding(12.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Icon(HomeIcons.Back, null, modifier = Modifier.size(18.dp))
            Text(title)
        }
    }
}
