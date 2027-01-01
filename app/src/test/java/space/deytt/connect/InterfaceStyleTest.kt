package space.deytt.connect

import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.Assert.assertTrue
import kotlin.math.pow

class InterfaceStyleTest {
    @Test fun materialTextHasReadableContrast() {
        fun channel(value: Int): Double {
            val srgb = (value and 255) / 255.0
            return if (srgb <= .04045) srgb / 12.92 else ((srgb + .055) / 1.055).pow(2.4)
        }
        fun luminance(rgb: Int) = .2126 * channel(rgb shr 16) + .7152 * channel(rgb shr 8) + .0722 * channel(rgb)
        val original = DeyttUi.style
        val originalDark = DeyttUi.materialDark
        try {
            DeyttUi.style = InterfaceStyle.MATERIAL
            for (dark in listOf(false, true)) {
                DeyttUi.materialDark = dark
                assertEquals(dark, luminance(DeyttUi.BG) < .2)
                for (background in listOf(DeyttUi.BG, DeyttUi.SURFACE, DeyttUi.SURFACE_2, DeyttUi.SELECTED)) {
                    for (ink in listOf(DeyttUi.TEXT, DeyttUi.MUTED, DeyttUi.ACTIVE)) {
                        val a = luminance(background) + .05
                        val b = luminance(ink) + .05
                        assertTrue(maxOf(a, b) / minOf(a, b) >= 4.5)
                    }
                }
            }
            DeyttUi.style = InterfaceStyle.CLASSIC
            val bg = DeyttUi.BG
            DeyttUi.materialDark = !DeyttUi.materialDark
            assertEquals(bg, DeyttUi.BG)
        } finally {
            DeyttUi.materialDark = originalDark
            DeyttUi.style = original
        }
    }

    @Test fun dockTracksSwipeAndReversesWithoutWaitingForSelection() {
        val weights = FloatArray(4)
        for (fraction in listOf(0f, .25f, .75f, .5f, 0f)) {
            updateTabWeights(weights, 1, fraction)
            assertEquals(listOf(0f, 1f - fraction, fraction, 0f), weights.toList())
        }
        updateTabWeights(weights, 3, .2f)
        assertEquals(listOf(0f, 0f, 0f, 1f), weights.toList())
    }

    @Test fun restoresSavedStylesAndDefaultsToClassic() {
        assertEquals(InterfaceStyle.CLASSIC, InterfaceStyle.restore(null))
        assertEquals(InterfaceStyle.CLASSIC, InterfaceStyle.restore("unknown"))
        InterfaceStyle.entries.forEach { assertEquals(it, InterfaceStyle.restore(it.name)) }
    }

    @Test fun onlyMaterialSupportsLightScheme() {
        assertEquals(false, InterfaceStyle.CLASSIC.supportsLightScheme)
        assertEquals(true, InterfaceStyle.MATERIAL.supportsLightScheme)
        assertEquals(InterfaceStyle.MATERIAL, InterfaceStyle.restore("SIGNAL"))
        assertEquals(listOf(InterfaceStyle.CLASSIC, InterfaceStyle.MATERIAL), InterfaceStyle.entries.toList())
    }
}
