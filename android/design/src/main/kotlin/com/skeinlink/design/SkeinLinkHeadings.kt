package com.skeinlink.design

import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

fun Modifier.skeinLinkHeadingInset(): Modifier = padding(start = 4.dp)

@Composable
fun SkeinLinkPageHeader(
    title: String,
    modifier: Modifier = Modifier,
    trailing: @Composable RowScope.() -> Unit = {},
) {
    Row(modifier.fillMaxWidth().heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(
            title,
            Modifier.weight(1f).skeinLinkHeadingInset().semantics { heading() },
            fontSize = 24.sp,
            lineHeight = 31.sp,
            fontWeight = FontWeight.SemiBold,
        )
        trailing()
    }
}

@Composable
fun SkeinLinkPageDescription(
    text: String,
    modifier: Modifier = Modifier,
) {
    Text(
        text,
        modifier.skeinLinkHeadingInset().padding(top = 10.dp, bottom = 18.dp),
        fontSize = 12.sp,
        lineHeight = 20.sp,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
    )
}
