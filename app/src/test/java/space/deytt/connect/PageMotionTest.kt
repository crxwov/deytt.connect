package space.deytt.connect

import org.junit.Assert.assertEquals
import org.junit.Test

class PageMotionTest {
    @Test
    fun pageDepthIsSymmetricClampedAndExactAtRest() {
        assertEquals(0f, PageMotion.depth(0f), 0f)
        assertEquals(.5f, PageMotion.depth(.5f), 0f)
        assertEquals(PageMotion.depth(.25f), PageMotion.depth(-.25f), 0f)
        assertEquals(1f, PageMotion.depth(-2f), 0f)
    }

    @Test
    fun cardsStayStillInTheCenterAndWhenExpandedBeyondTheViewport() {
        assertEquals(0f, PageMotion.edge(75, 135, 320, 60), 0f)
        assertEquals(0f, PageMotion.edge(-100, 500, 320, 60), 0f)
        assertEquals(-.5f, PageMotion.edge(-30, 30, 320, 60), 0f)
        assertEquals(.5f, PageMotion.edge(290, 350, 320, 60), 0f)
        assertEquals(1f, PageMotion.edge(400, 460, 320, 60), 0f)
    }
}
