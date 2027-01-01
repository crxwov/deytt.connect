package space.deytt.connect

import android.app.Dialog
import android.graphics.Color
import android.graphics.drawable.ColorDrawable
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.FrameLayout
import space.deytt.connect.DeyttUi.dp
import space.deytt.connect.DeyttUi.motionAllowed

internal object BottomSheetHelper {
    fun show(host: MainActivity, dialog: Dialog, content: View) {
        val container = FrameLayout(host).apply {
            setPadding(host.dp(14), 0, host.dp(14), host.dp(20))
            addView(
                content,
                FrameLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT,
                    ViewGroup.LayoutParams.WRAP_CONTENT,
                    Gravity.BOTTOM,
                ),
            )
            setOnClickListener { dialog.dismiss() }
        }
        content.setOnClickListener { /* prevent dismissal on clicking inside content */ }
        dialog.setContentView(container)
        dialog.setCanceledOnTouchOutside(true)
        dialog.show()
        dialog.window?.apply {
            setBackgroundDrawable(ColorDrawable(Color.TRANSPARENT))
            setDimAmount(.58f)
            setGravity(Gravity.BOTTOM)
            setLayout(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT)
        }
        dialog.window?.setLayout(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT)
        if (with(DeyttUi) { host.motionAllowed() }) {
            content.animate().cancel()
            content.alpha = 0f
            content.translationY = host.dp(110).toFloat()
            content.scaleX = 0.93f
            content.scaleY = 0.93f
            content.animate()
                .alpha(1f)
                .translationY(0f)
                .scaleX(1f)
                .scaleY(1f)
                .setDuration(380L)
                .setInterpolator(DeyttUi.appleSpring)
                .start()
        }
    }
}
