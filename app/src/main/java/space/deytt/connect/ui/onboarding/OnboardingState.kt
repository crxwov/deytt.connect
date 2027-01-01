package space.deytt.connect

internal enum class OnboardingStep {
    STARTUP,
    WELCOME,
    LOCATION_PREVIEW,
    STYLE_TRANSITION,
    STYLE_SELECTION,
    FIRST_CONNECTION,
    WAITING_VPN_PERMISSION,
    CONNECTING,
    CONNECTED,
    REVEALING_HOME,
    COMPLETED,
    ERROR,
}

internal data class OnboardingUiState(
    val step: OnboardingStep = OnboardingStep.STARTUP,
    val locationPreviewWithPoint: Boolean = true,
    val selectedStyle: InterfaceStyle = InterfaceStyle.MATERIAL,
    val selectedMaterialDark: Boolean = true,
    val errorTitle: String? = null,
    val errorDetail: String? = null,
    val canRetry: Boolean = true,
    val requiresSetup: Boolean = false,
    val isReplay: Boolean = false,
)

internal object OnboardingStateMachine {
    fun backTarget(step: OnboardingStep): OnboardingStep? = when (step) {
        OnboardingStep.STYLE_SELECTION,
        OnboardingStep.STYLE_TRANSITION,
        -> OnboardingStep.LOCATION_PREVIEW
        OnboardingStep.FIRST_CONNECTION,
        OnboardingStep.ERROR,
        -> OnboardingStep.STYLE_SELECTION
        OnboardingStep.LOCATION_PREVIEW,
        OnboardingStep.WELCOME,
        OnboardingStep.STARTUP,
        OnboardingStep.WAITING_VPN_PERMISSION,
        OnboardingStep.CONNECTING,
        OnboardingStep.CONNECTED,
        OnboardingStep.REVEALING_HOME,
        OnboardingStep.COMPLETED,
        -> null
    }

    fun restoreStep(saved: OnboardingStep?, isVpnRunning: Boolean): OnboardingStep {
        if (saved == null) return OnboardingStep.STARTUP
        return when (saved) {
            OnboardingStep.STARTUP,
            OnboardingStep.WELCOME,
            -> OnboardingStep.LOCATION_PREVIEW
            OnboardingStep.STYLE_TRANSITION -> OnboardingStep.STYLE_SELECTION
            OnboardingStep.WAITING_VPN_PERMISSION -> if (isVpnRunning) OnboardingStep.CONNECTED else saved
            OnboardingStep.CONNECTING,
            OnboardingStep.ERROR,
            -> if (isVpnRunning) OnboardingStep.CONNECTED else OnboardingStep.FIRST_CONNECTION
            OnboardingStep.CONNECTED,
            OnboardingStep.REVEALING_HOME,
            -> OnboardingStep.REVEALING_HOME
            OnboardingStep.COMPLETED -> OnboardingStep.COMPLETED
            OnboardingStep.LOCATION_PREVIEW,
            OnboardingStep.STYLE_SELECTION,
            OnboardingStep.FIRST_CONNECTION,
            -> saved
        }
    }

    fun onVpnPhase(current: OnboardingStep, phase: VpnPhase): OnboardingStep = when (phase) {
        VpnPhase.STARTING, VpnPhase.CHECKING -> {
            if (current == OnboardingStep.FIRST_CONNECTION ||
                current == OnboardingStep.WAITING_VPN_PERMISSION ||
                current == OnboardingStep.CONNECTING ||
                current == OnboardingStep.ERROR
            ) OnboardingStep.CONNECTING else current
        }
        VpnPhase.CONNECTED -> {
            if (current == OnboardingStep.FIRST_CONNECTION ||
                current == OnboardingStep.WAITING_VPN_PERMISSION ||
                current == OnboardingStep.CONNECTING ||
                current == OnboardingStep.ERROR
            ) OnboardingStep.CONNECTED else current
        }
        VpnPhase.ERROR -> {
            if (current == OnboardingStep.WAITING_VPN_PERMISSION ||
                current == OnboardingStep.CONNECTING ||
                current == OnboardingStep.FIRST_CONNECTION
            ) OnboardingStep.ERROR else current
        }
        VpnPhase.IDLE, VpnPhase.STOPPING -> {
            if (current == OnboardingStep.CONNECTING) OnboardingStep.FIRST_CONNECTION else current
        }
    }

    fun canStartConnect(step: OnboardingStep): Boolean =
        step == OnboardingStep.FIRST_CONNECTION || step == OnboardingStep.ERROR

    fun isPersistedStep(step: OnboardingStep): Boolean = when (step) {
        OnboardingStep.LOCATION_PREVIEW,
        OnboardingStep.STYLE_SELECTION,
        OnboardingStep.FIRST_CONNECTION,
        -> true
        else -> false
    }
}
