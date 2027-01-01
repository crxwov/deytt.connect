package space.deytt.connect

import android.animation.AnimatorSet
import android.animation.ObjectAnimator
import android.animation.ValueAnimator
import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Rect
import android.graphics.RectF
import android.graphics.drawable.GradientDrawable
import android.os.Handler
import android.os.Looper
import android.util.TypedValue
import android.view.Choreographer
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.view.animation.DecelerateInterpolator
import android.widget.FrameLayout
import android.widget.TextView
import kotlin.math.abs
import kotlin.math.hypot
import kotlin.math.max
import kotlin.math.min

/**
 * Interactive pixel mascot (Dayti) for Android, faithfully matching the desktop
 * physics.js + dayti.js + dayti.css mechanics:
 * - 75x88dp hitbox with 150x150dp pixel sprite centered at (-37.5dp, -42dp), FOOT = 77dp
 * - Gravity 1500dp/s^2, swept platform collision, wall bounce * -0.25
 * - Squash-and-stretch landing impact, flight tilt, button edge walk-off
 * - Drag-and-throw with smoothed velocity ("аккуратно, я без парашюта" when > 600dp/s)
 * - Tap jump and 4+ rapid taps annoyed state ("пожалуйста, помедленнее — я не кнопка")
 * - Roaming between home action & measure buttons, measure reaction, VPN status remarks
 */
class DaytiMascotView(context: Context) : FrameLayout(context) {

    enum class Pose { IDLE, HAPPY, ANNOYED }
    enum class State { IDLE, WALKING, JUMPING, FALLING, DRAGGING, SLEEPING }

    private data class Surface(
        val id: String,
        val left: Float,
        val right: Float,
        val top: Float
    )

    private val density = resources.displayMetrics.density
    private val physicsScale = density * 75f / 96f
    private val boxWidth = 96f * physicsScale
    private val boxHeight = 112f * physicsScale
    private val footOffset = 98f * physicsScale
    private val spriteSize = 192f * physicsScale
    private val spriteOffsetX = -48f * physicsScale
    private val spriteOffsetY = -54f * physicsScale
    private val gravity = 1500f * physicsScale
    private val marginPx = 8f * density

    private var sleepBitmap: Bitmap? = null
    private var sleepFrame = 0
    private var sleepAnimation: ObjectAnimator? = null
    private var spritesBitmap: Bitmap? = null
    private var cellW = 0
    private var cellH = 0

    private var posX = 0f
    private var posY = 0f
    private var velX = 0f
    private var velY = 0f
    private var facingLeft = false
    private var supportId: String? = null
    private var placed = false

    private var state = State.IDLE
    private var pose = Pose.IDLE
    private var strideFrame = 0
    private var lastStrideSwitchMs = 0L

    private val handler = Handler(Looper.getMainLooper())
    private val choreographer = Choreographer.getInstance()
    private var motionEnabled = true
    private var isTicking = false
    private var lastFrameNs = 0L

    private var dragActive = false
    private var dragMoved = false
    private var dragOffsetX = 0f
    private var dragOffsetY = 0f
    private var dragStartRawX = 0f
    private var dragStartRawY = 0f
    private var dragLastRawX = 0f
    private var dragLastRawY = 0f
    private var dragLastMs = 0L
    private var dragVx = 0f
    private var dragVy = 0f

    private var tapCount = 0
    private var lastTapMs = 0L
    private var pendingMeasure = false
    private var lastStatusKey = ""
    private var lastSpeech = ""
    private var lastSpokeMs = 0L
    private var remarkIndex = 0
    private var impactAnim: AnimatorSet? = null

    private val registeredPlatforms = linkedMapOf<String, View>()
    private var cachedSurfaces = emptyList<Surface>()
    private var dock: View? = null

    private val spriteView: View
    private val speechView: TextView

    private val idleRemarks = listOf(
        "пока прогуляюсь по кнопкам",
        "эту кнопку я только перешагну",
        "косынка на месте. можно в путь",
        "если мешаю — перетащи меня"
    )

    private val tickRunnable = object : Choreographer.FrameCallback {
        override fun doFrame(nowNs: Long) {
            if (!isTicking || visibility != View.VISIBLE || dragActive) return
            val dt = if (lastFrameNs == 0L) 1f / 60f else clamp((nowNs - lastFrameNs) / 1_000_000_000f, 0f, 1f / 30f)
            lastFrameNs = nowNs

            if (state == State.WALKING && System.currentTimeMillis() - lastStrideSwitchMs > 130L) {
                strideFrame = 1 - strideFrame
                lastStrideSwitchMs = System.currentTimeMillis()
            }

            advancePhysics(dt)
            spriteView.invalidate()

            if (isTicking) {
                choreographer.postFrameCallback(this)
            }
        }
    }

    private val settleSleepRunnable: Runnable = Runnable {
        if (state == State.SLEEPING) { sleepFrame = 1; spriteView.invalidate(); handler.postDelayed(finishSleepRunnable, 450L) }
    }
    private val finishSleepRunnable: Runnable = Runnable {
        if (state == State.SLEEPING) {
            sleepFrame = 2
            spriteView.invalidate()
            if (motionEnabled) {
                sleepAnimation = ObjectAnimator.ofFloat(spriteView, View.SCALE_Y, .98f, 1f, .98f).apply {
                    duration = 3000L; repeatCount = ValueAnimator.INFINITE; start()
                }
            }
            handler.postDelayed(wakeSleepRunnable, 18000L + (Math.random() * 12000L).toLong())
        }
    }
    private val wakeSleepRunnable = Runnable { if (state == State.SLEEPING) { stopSleeping(); startEdgeWalkOff() } }
    private val roamRunnable = Runnable { roam() }
    private val roamHopRunnable = Runnable { beginRoam() }
    private val edgeWalkRunnable = Runnable { startEdgeWalkOff() }
    private val hideSpeechRunnable = Runnable { speechView.visibility = View.GONE }

    init {
        clipChildren = false
        clipToPadding = false
        visibility = View.GONE

        try {
            context.assets.open("dayti/sprites.png").use { stream ->
                spritesBitmap = BitmapFactory.decodeStream(stream)?.also { bmp ->
                    cellW = bmp.width / 3
                    cellH = bmp.height / 2
                }
            }
        } catch (_: Throwable) {
            spritesBitmap = null
        }

        sleepBitmap = runCatching { context.assets.open("dayti/sleep.png").use(BitmapFactory::decodeStream) }.getOrNull()

        val spritePaint = Paint().apply {
            isFilterBitmap = false
            isAntiAlias = false
        }
        val srcRect = Rect()
        val dstRect = RectF()

        spriteView = object : View(context) {
            override fun onDraw(canvas: Canvas) {
                val sleeping = sleepBitmap
                if (state == State.SLEEPING && sleeping != null) {
                    val cell = sleeping.width / 3
                    srcRect.set(sleepFrame * cell, 0, (sleepFrame + 1) * cell, sleeping.height)
                    val size = 144f * physicsScale
                    val left = (boxWidth - size) / 2f
                    val top = footOffset - 128f * physicsScale
                    dstRect.set(left, top, left + size, top + size)
                    canvas.save()
                    if (facingLeft) canvas.scale(-1f, 1f, boxWidth / 2f, footOffset)
                    canvas.drawBitmap(sleeping, srcRect, dstRect, spritePaint)
                    canvas.restore()
                    return
                }
                val bmp = spritesBitmap ?: return
                if (cellW <= 0 || cellH <= 0) return

                val (col, row) = when {
                    pose == Pose.HAPPY -> 0 to 1
                    pose == Pose.ANNOYED -> 1 to 1
                    state == State.JUMPING -> 1 to 0
                    state == State.FALLING -> 2 to 0
                    state == State.WALKING -> (if (strideFrame == 0) 1 else 2) to 0
                    else -> 0 to 0
                }

                srcRect.set(col * cellW, row * cellH, (col + 1) * cellW, (row + 1) * cellH)
                // Register the moving frames against the idle head position.
                val frameOffset = if (row == 0) (when (col) { 1 -> 8f; 2 -> 15f; else -> 0f }) * spriteSize / cellW else 0f
                dstRect.set(spriteOffsetX + frameOffset, spriteOffsetY, spriteOffsetX + spriteSize + frameOffset, spriteOffsetY + spriteSize)

                canvas.save()
                if (facingLeft) {
                    canvas.scale(-1f, 1f, boxWidth / 2f, boxHeight / 2f)
                }
                canvas.drawBitmap(bmp, srcRect, dstRect, spritePaint)
                canvas.restore()
            }
        }

        addView(spriteView, LayoutParams(boxWidth.toInt(), boxHeight.toInt()))

        speechView = TextView(context).apply {
            visibility = View.GONE
            setTextColor(if (DeyttUi.style == InterfaceStyle.MATERIAL) DeyttUi.TEXT else Color.parseColor("#F5F7FA"))
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f)
            setPadding((11 * density).toInt(), (7 * density).toInt(), (11 * density).toInt(), (7 * density).toInt())
            maxWidth = (220 * density).toInt()
            background = GradientDrawable().apply {
                setColor(if (DeyttUi.style == InterfaceStyle.MATERIAL) DeyttUi.SELECTED else Color.parseColor("#EB14181F"))
                cornerRadius = 12f * density
                setStroke((1 * density).toInt(), Color.parseColor("#33FFFFFF"))
            }
        }

        spriteView.contentDescription = "deytty: нажмите, чтобы подпрыгнуть, или перетащите"
        spriteView.isFocusable = true
        spriteView.setOnClickListener { (parent as? ViewGroup)?.let(::onTap) }
        spriteView.setOnTouchListener { _, event -> handleTouch(event) }
    }

    override fun onAttachedToWindow() {
        super.onAttachedToWindow()
        val parentView = parent as? ViewGroup ?: return
        if (speechView.parent !== parentView) {
            (speechView.parent as? ViewGroup)?.removeView(speechView)
            parentView.addView(speechView, LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT))
        }
    }

    override fun onDetachedFromWindow() {
        hide()
        // The parent is iterating its children. Reparent the bubble on the next attach.
        super.onDetachedFromWindow()
    }

    fun setMotionEnabled(enabled: Boolean) {
        if (motionEnabled == enabled) return
        motionEnabled = enabled
        if (enabled) {
            scheduleRoam()
        } else {
            stopSleeping()
            stopPhysics()
            impactAnim?.cancel()
            handler.removeCallbacksAndMessages(null)
            spriteView.scaleX = 1f
            spriteView.scaleY = 1f
            speechView.visibility = View.GONE
            (parent as? ViewGroup)?.let { parentView ->
                posY = floorY(parentView)
                constrain(parentView)
                applyPosition()
            }
        }
    }

    fun registerPlatform(id: String, view: View) {
        registeredPlatforms[id] = view
    }

    fun setDock(view: View) {
        dock = view
        view.addOnLayoutChangeListener { _, _, _, _, _, _, _, _, _ -> updatePlatformBounds() }
    }

    fun updatePlatformBounds() {
        val parentView = parent as? ViewGroup ?: return
        if (visibility != View.VISIBLE || parentView.width <= 0 || parentView.height <= 0) return
        if (!placed) {
            placeInitially()
            return
        }
        collectSurfaces(parentView)
        cachedSurfaces.firstOrNull { it.id == supportId }?.let {
            posY = it.top - footOffset
        }
        constrain(parentView)
        applyPosition()
    }

    fun show() {
        if (spritesBitmap == null) return
        if (visibility == View.VISIBLE) return
        visibility = View.VISIBLE
        post {
            if (visibility != View.VISIBLE || state == State.SLEEPING || dragActive) return@post
            placeInitially()
            scheduleRoam(4000L + (Math.random() * 3000L).toLong())
        }
    }

    fun hide() {
        if (visibility != View.GONE) {
            visibility = View.GONE
        }
        dragActive = false
        pendingMeasure = false
        stopSleeping()
        stopPhysics()
        handler.removeCallbacksAndMessages(null)
        impactAnim?.cancel()
        spriteView.scaleX = 1f
        spriteView.scaleY = 1f
        speechView.visibility = View.GONE
    }

    fun onMeasureStarted(measureButton: View) {
        if (visibility != View.VISIBLE) return
        pendingMeasure = true
        val english = AppLanguage.current(context) == AppLanguage.EN
        say(if (english) "checking speed and ping now" else "сейчас посмотрим на скорость и отклик", force = true)
        hopToView(measureButton)
    }

    fun onMeasureCompleted(speedText: String?, latencyText: String?) {
        if (visibility != View.VISIBLE || !pendingMeasure) return
        pendingMeasure = false
        val english = AppLanguage.current(context) == AppLanguage.EN
        val parts = mutableListOf<String>()
        val cleanSpeed = speedText?.trim().orEmpty()
        val cleanLatency = latencyText?.trim().orEmpty()
        if (cleanSpeed.isNotEmpty() && cleanSpeed != "—" && cleanSpeed != "…") {
            parts.add(cleanSpeed.lowercase())
        }
        if (cleanLatency.isNotEmpty() && cleanLatency != "—" && cleanLatency != "…") {
            parts.add(if (english) "ping ${cleanLatency.lowercase()}" else "отклик ${cleanLatency.lowercase()}")
        }
        val message = if (parts.isNotEmpty()) {
            if (english) "check done: ${parts.joinToString(" · ")}" else "замер готов: ${parts.joinToString(" · ")}"
        } else {
            if (english) "check failed. try again?" else "замер не получился. попробуем ещё?"
        }
        say(message, force = true)
    }

    fun onTunnelStatusChanged(statusLabel: String, tone: String, city: String? = null) {
        if (visibility != View.VISIBLE || statusLabel.isBlank()) return
        val key = "$statusLabel|$tone|${city.orEmpty()}"
        if (key == lastStatusKey) return
        lastStatusKey = key
        val english = AppLanguage.current(context) == AppLanguage.EN
        val location = if (!city.isNullOrBlank()) " · ${city.lowercase()}" else ""
        val comment = when (tone) {
            "good" -> if (english) ". all good" else ". можно выдохнуть"
            "error", "bad" -> if (english) ". let's check what happened" else ". давай проверим, что случилось"
            else -> if (english) ". waiting for now" else ". я пока подожду"
        }
        say("${statusLabel.lowercase()}$location$comment", force = true)
    }

    fun hopToView(target: View) {
        if (visibility != View.VISIBLE || dragActive || !motionEnabled) return
        val parentView = parent as? ViewGroup ?: return
        if (parentView.width <= 0 || parentView.height <= 0) return

        stopSleeping()
        stopPhysics()
        collectSurfaces(parentView)

        val targetLoc = IntArray(2)
        val parentLoc = IntArray(2)
        target.getLocationInWindow(targetLoc)
        parentView.getLocationInWindow(parentLoc)
        val relLeft = (targetLoc[0] - parentLoc[0]).toFloat()
        val relTop = (targetLoc[1] - parentLoc[1]).toFloat()
        val relRight = relLeft + target.width

        val targetX = if (posX + boxWidth / 2f > relLeft + target.width / 2f) {
            relLeft + 18f * physicsScale
        } else {
            relRight - boxWidth - 18f * physicsScale
        }
        val destX = clamp(targetX, marginPx, max(marginPx, parentView.width - boxWidth - marginPx))
        val destY = max(marginPx, relTop - footOffset)

        jumpTo(destX, destY, duration = 0.95f)
        startPhysics()
    }

    fun say(text: String, force: Boolean = false) {
        val now = System.currentTimeMillis()
        if (text.isBlank() || visibility != View.VISIBLE) return
        if (!force && ((text == lastSpeech && now - lastSpokeMs < 8000L) || now - lastSpokeMs < 6000L)) return

        handler.removeCallbacks(hideSpeechRunnable)
        speechView.text = text
        speechView.visibility = View.VISIBLE
        lastSpeech = text
        lastSpokeMs = now
        positionSpeechBubble()
        handler.postDelayed(hideSpeechRunnable, 4500L)
    }

    private fun placeInitially() {
        val parentView = parent as? ViewGroup ?: return
        if (parentView.width <= 0 || parentView.height <= 0) return
        if (!placed) {
            collectSurfaces(parentView)
            posX = parentView.width - boxWidth - 20f * density
            posY = floorY(parentView)
            constrain(parentView)
            supportId = "floor"
            placed = true
            applyPosition()
        } else {
            updatePlatformBounds()
        }
    }

    private fun floorY(parentView: ViewGroup): Float {
        return cachedSurfaces.lastOrNull()?.let { max(marginPx, it.top - footOffset) }
            ?: max(marginPx, parentView.height - boxHeight - marginPx)
    }

    private fun collectSurfaces(parentView: ViewGroup) {
        val pLoc = IntArray(2)
        parentView.getLocationInWindow(pLoc)
        val list = mutableListOf<Surface>()
        for ((id, view) in registeredPlatforms) {
            if (!view.isShown || view.width <= 0 || view.height <= 0) continue
            val loc = IntArray(2)
            view.getLocationInWindow(loc)
            val left = (loc[0] - pLoc[0]).toFloat() + 4f * density
            val right = (loc[0] - pLoc[0]).toFloat() + view.width - 4f * density
            val top = (loc[1] - pLoc[1]).toFloat()
            if (top >= marginPx + footOffset && top < parentView.height && right > left) {
                list.add(Surface(id, left, right, top))
            }
        }
        val floorTop = dock?.takeIf { it.isLaidOut && it.isShown }?.let { bar ->
            val location = IntArray(2).also(bar::getLocationInWindow)
            (location[1] - pLoc[1]).toFloat().coerceIn(0f, parentView.height.toFloat())
        } ?: (parentView.height - boxHeight - marginPx + footOffset)
        list.removeAll { it.top >= floorTop }
        list.add(Surface("floor", marginPx, max(marginPx, parentView.width - marginPx), floorTop))
        cachedSurfaces = list
    }

    private fun handleTouch(event: MotionEvent): Boolean {
        val parentView = parent as? ViewGroup ?: return false
        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                parentView.requestDisallowInterceptTouchEvent(true)
                stopSleeping()
                stopPhysics()
                dragActive = true
                dragMoved = false
                dragStartRawX = event.rawX
                dragStartRawY = event.rawY
                dragLastRawX = event.rawX
                dragLastRawY = event.rawY
                dragLastMs = event.eventTime
                dragVx = 0f
                dragVy = 0f
                dragOffsetX = event.rawX - posX
                dragOffsetY = event.rawY - posY
                return true
            }
            MotionEvent.ACTION_MOVE -> {
                if (!dragActive) return false
                val dt = max(1L, event.eventTime - dragLastMs) / 1000f
                val instVx = clamp((event.rawX - dragLastRawX) / dt, -1200f * physicsScale, 1200f * physicsScale)
                val instVy = clamp((event.rawY - dragLastRawY) / dt, -1200f * physicsScale, 1200f * physicsScale)
                dragVx = instVx * 0.65f + dragVx * 0.35f
                dragVy = instVy * 0.65f + dragVy * 0.35f
                dragLastRawX = event.rawX
                dragLastRawY = event.rawY
                dragLastMs = event.eventTime

                if (!dragMoved && hypot(event.rawX - dragStartRawX, event.rawY - dragStartRawY) > 6f * density) {
                    dragMoved = true
                }
                if (!dragMoved) return true

                supportId = null
                posX = event.rawX - dragOffsetX
                posY = event.rawY - dragOffsetY
                constrain(parentView)
                state = State.DRAGGING
                pose = Pose.HAPPY
                spriteView.rotation = if (motionEnabled) clamp(dragVx / (100f * physicsScale), -8f, 8f) else 0f
                if (abs(dragVx) > 10f * physicsScale) facingLeft = dragVx < 0
                applyPosition()
                spriteView.invalidate()
                return true
            }
            MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                parentView.requestDisallowInterceptTouchEvent(false)
                if (!dragActive) return false
                dragActive = false
                spriteView.rotation = 0f

                if (event.actionMasked == MotionEvent.ACTION_CANCEL) {
                    pose = Pose.IDLE
                    spriteView.invalidate()
                    return true
                }
                if (!dragMoved) {
                    spriteView.performClick()
                    return true
                }

                supportId = null
                pose = Pose.IDLE
                val fresh = event.actionMasked != MotionEvent.ACTION_CANCEL && (event.eventTime - dragLastMs) < 80L
                velX = if (fresh) dragVx else 0f
                velY = if (fresh) dragVy else 0f
                if (hypot(velX, velY) > 600f * physicsScale) {
                    say("аккуратно, я без парашюта")
                }
                collectSurfaces(parentView)
                state = if (velY < 0) State.JUMPING else State.FALLING
                startPhysics()
                return true
            }
        }
        return false
    }

    private fun onTap(parentView: ViewGroup) {
        stopSleeping()
        stopPhysics()
        val now = System.currentTimeMillis()
        tapCount = if (now - lastTapMs < 1500L) tapCount + 1 else 1
        lastTapMs = now

        if (tapCount >= 4) {
            pose = Pose.ANNOYED
            say("пожалуйста, помедленнее — я не кнопка", force = true)
            spriteView.invalidate()
            scheduleRoam()
            handler.postDelayed({
                if (pose == Pose.ANNOYED) {
                    pose = Pose.IDLE
                    spriteView.invalidate()
                }
            }, 2200L)
            return
        }

        pose = Pose.HAPPY
        collectSurfaces(parentView)
        supportId = null
        velX = (if (tapCount % 2 == 1) -1 else 1) * 75f * physicsScale
        velY = -350f * physicsScale
        facingLeft = velX < 0
        state = State.JUMPING
        startPhysics()
        handler.postDelayed({
            if (pose == Pose.HAPPY) {
                pose = Pose.IDLE
                spriteView.invalidate()
            }
        }, 900L)
    }

    private fun jumpTo(destX: Float, destY: Float, duration: Float = 0.95f) {
        velX = (destX - posX) / duration
        velY = (destY - posY) / duration - gravity * duration / 2f
        facingLeft = velX < 0
        supportId = null
        state = State.JUMPING
    }

    private fun roam() {
        if (visibility != View.VISIBLE || dragActive || isTicking) {
            scheduleRoam()
            return
        }
        say(idleRemarks[remarkIndex++ % idleRemarks.size])
        pose = Pose.HAPPY
        spriteView.invalidate()
        handler.postDelayed(roamHopRunnable, 650L)
    }

    private fun beginRoam() {
        if (visibility != View.VISIBLE || !motionEnabled || dragActive || isTicking || state == State.SLEEPING) return
        val action = registeredPlatforms["action"]
        val measure = registeredPlatforms["measure"]
        val target = if (remarkIndex % 2 == 1 && action != null && action.isShown && action.width > 0) {
            action
        } else {
            measure
        }
        if (target != null && target.isShown && target.width > 0) {
            hopToView(target)
        } else {
            scheduleRoam()
        }
    }

    private fun advancePhysics(dt: Float) {
        val parentView = parent as? ViewGroup ?: return
        val maxX = max(marginPx, parentView.width - boxWidth - marginPx)
        val oldX = posX
        val oldFoot = posY + footOffset
        val currentSupport = cachedSurfaces.firstOrNull { it.id == supportId }

        posX += velX * dt
        val hitWall = posX < marginPx || posX > maxX
        if (hitWall) velX = 0f
        posX = clamp(posX, marginPx, maxX)
        if (abs(velX) > 5f * physicsScale) {
            facingLeft = velX < 0
        }

        val center = posX + boxWidth / 2f
        if (currentSupport != null && center >= currentSupport.left && center <= currentSupport.right) {
            posY = currentSupport.top - footOffset
            velY = 0f
            state = if (abs(velX) > 5f * physicsScale) State.WALKING else State.IDLE
            spriteView.rotation = 0f
            applyPosition()
            if (hitWall) {
                stopSleeping()
                stopPhysics()
                scheduleRoam()
            }
            return
        }

        supportId = null
        posY += velY * dt + gravity * dt * dt / 2f
        velY += gravity * dt
        if (posY < marginPx) {
            posY = marginPx
            velY = max(0f, velY)
        }

        state = if (velY < 0f) State.JUMPING else State.FALLING
        spriteView.rotation = clamp(velX / (65f * physicsScale), -12f, 12f)

        if (velY >= 0f) {
            val newFoot = posY + footOffset
            val landing = cachedSurfaces
                .filter { s ->
                    if (oldFoot > s.top + .5f * physicsScale || newFoot < s.top) return@filter false
                    val fraction = clamp((s.top - oldFoot) / max(0.001f, newFoot - oldFoot), 0f, 1f)
                    val landingCenter = oldX + (posX - oldX) * fraction + boxWidth / 2f
                    landingCenter in s.left..s.right
                }
                .minByOrNull { it.top }

            if (landing != null) {
                val impactSpeed = velY
                posY = landing.top - footOffset
                velX = 0f
                velY = 0f
                supportId = landing.id
                onLanding(landing, impactSpeed)
                return
            }
        }

        constrain(parentView)
        applyPosition()
    }

    private fun onLanding(surface: Surface, impactSpeed: Float) {
        stopSleeping()
        stopPhysics()
        applyPosition()
        playLandingImpact(impactSpeed)
        if (surface.id == "floor") {
            scheduleRoam()
            return
        }
        if (Math.random() < .25 && sleepBitmap != null) { startSleep(); return }
        handler.removeCallbacks(edgeWalkRunnable)
        handler.postDelayed(edgeWalkRunnable, 1200L)
    }

    private fun startSleep() {
        stopSleeping()
        stopPhysics()
        impactAnim?.cancel()
        spriteView.scaleX = 1f; spriteView.scaleY = 1f
        spriteView.pivotX = boxWidth / 2f; spriteView.pivotY = footOffset
        speechView.visibility = View.GONE
        state = State.SLEEPING; pose = Pose.IDLE; sleepFrame = 0
        spriteView.invalidate()
        handler.postDelayed(settleSleepRunnable, 550L)
    }

    private fun stopSleeping() {
        handler.removeCallbacks(settleSleepRunnable)
        handler.removeCallbacks(finishSleepRunnable)
        handler.removeCallbacks(wakeSleepRunnable)
        sleepAnimation?.cancel(); sleepAnimation = null
        spriteView.scaleX = 1f; spriteView.scaleY = 1f
        if (state == State.SLEEPING) state = State.IDLE
    }

    private fun startEdgeWalkOff() {
        if (visibility != View.VISIBLE || dragActive || supportId == null || supportId == "floor") return
        val surface = cachedSurfaces.firstOrNull { it.id == supportId } ?: return
        val center = posX + boxWidth / 2f
        velX = if (center < (surface.left + surface.right) / 2f) -115f * physicsScale else 115f * physicsScale
        facingLeft = velX < 0
        state = State.WALKING
        startPhysics()
    }

    private fun playLandingImpact(impactSpeed: Float) {
        if (!motionEnabled) return
        impactAnim?.cancel()
        val squash = clamp(impactSpeed / (2400f * physicsScale), 0.08f, 0.23f)
        spriteView.pivotX = boxWidth / 2f
        spriteView.pivotY = footOffset
        val sx = ObjectAnimator.ofFloat(spriteView, View.SCALE_X, 1.08f, 0.98f, 1f)
        val sy = ObjectAnimator.ofFloat(spriteView, View.SCALE_Y, 1f - squash, 1.04f, 1f)
        impactAnim = AnimatorSet().apply {
            playTogether(sx, sy)
            duration = 220L
            interpolator = DecelerateInterpolator()
            start()
        }
    }

    private fun constrain(parentView: ViewGroup) {
        posX = clamp(posX, marginPx, max(marginPx, parentView.width - boxWidth - marginPx))
        posY = clamp(posY, marginPx, floorY(parentView))
    }

    private fun applyPosition() {
        translationX = posX
        translationY = posY
        if (speechView.visibility == View.VISIBLE) {
            positionSpeechBubble()
        }
    }

    private fun positionSpeechBubble() {
        val parentView = parent as? ViewGroup ?: return
        if (parentView.width <= 0) return
        speechView.measure(
            MeasureSpec.makeMeasureSpec(parentView.width, MeasureSpec.AT_MOST),
            MeasureSpec.makeMeasureSpec(parentView.height, MeasureSpec.AT_MOST)
        )
        val w = speechView.measuredWidth
        val h = speechView.measuredHeight
        val targetX = clamp(posX + boxWidth / 2f - w / 2f, marginPx, max(marginPx, parentView.width - w - marginPx))
        val targetY = max(marginPx, posY - h - 6f * density)
        speechView.translationX = targetX
        speechView.translationY = targetY
    }

    private fun startPhysics() {
        if (isTicking || !motionEnabled) return
        isTicking = true
        lastFrameNs = 0L
        choreographer.postFrameCallback(tickRunnable)
    }

    private fun stopPhysics() {
        stopSleeping()
        isTicking = false
        choreographer.removeFrameCallback(tickRunnable)
        handler.removeCallbacks(roamRunnable)
        handler.removeCallbacks(roamHopRunnable)
        handler.removeCallbacks(edgeWalkRunnable)
        velX = 0f
        velY = 0f
        state = State.IDLE
        pose = Pose.IDLE
        spriteView.rotation = 0f
        spriteView.invalidate()
    }

    private fun scheduleRoam(delayMs: Long = 8000L + (Math.random() * 6000L).toLong()) {
        handler.removeCallbacks(roamRunnable)
        if (visibility == View.VISIBLE && !dragActive && motionEnabled) {
            handler.postDelayed(roamRunnable, delayMs)
        }
    }

    private fun clamp(v: Float, low: Float, high: Float): Float = max(low, min(v, max(low, high)))

    internal fun playOnboardingEntrance() {
        val parentView = parent as? ViewGroup ?: return
        if (!motionEnabled || parentView.height <= 0) return
        stopSleeping()
        posY = clamp(floorY(parentView) + 34f * density, 0f, parentView.height.toFloat())
        velX = 0f
        velY = -360f * physicsScale
        supportId = null
        state = State.JUMPING
        pose = Pose.HAPPY
        applyPosition()
        startPhysics()
    }
}
