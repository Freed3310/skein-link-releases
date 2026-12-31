package com.skeinlink.app

import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import com.skeinlink.design.SkeinLinkBackdrop
import com.skeinlink.design.SkeinLinkBrandTheme
import com.skeinlink.design.SkeinLinkPalette
import com.skeinlink.design.skeinLinkPalette

internal typealias HomePalette = SkeinLinkPalette

@Composable
internal fun homePalette(): HomePalette = skeinLinkPalette()

@Composable
internal fun HomeDesignTheme(content: @Composable () -> Unit) = SkeinLinkBrandTheme(content)

@Composable
internal fun HomeBackdrop(modifier: Modifier) = SkeinLinkBackdrop(modifier)
