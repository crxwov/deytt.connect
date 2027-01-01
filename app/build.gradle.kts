plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

val libXrayAndroidAar = listOf(
    rootProject.file("../.toolchain/libxray-v26.10.21/android/libxray-android/libXray.aar"),
    rootProject.file("../../.toolchain/libxray-v26.10.21/android/libxray-android/libXray.aar"),
).firstOrNull { it.isFile } ?: rootProject.file("../.toolchain/libxray-v26.10.21/android/libxray-android/libXray.aar")
if (!libXrayAndroidAar.isFile) {
    throw GradleException("Pinned libXray AAR is missing. Run scripts/fetch-libxray.sh android first.")
}

android {
    namespace = "space.deytt.connect"
    compileSdk = 35
    ndkVersion = "26.1.10909125"

    buildFeatures {
        buildConfig = true
    }
    sourceSets.getByName("main").assets.srcDir("../licenses/local-bypass")

    defaultConfig {
        applicationId = if (providers.gradleProperty("isolatedQa").orNull == "true") {
            providers.gradleProperty("qaApplicationId").orNull ?: "space.deytt.connect.qa"
        } else "space.deytt.connect"
        minSdk = 24
        targetSdk = 35
        // One APK covers supported phones and emulators without ABI-specific downloads.
        ndk { abiFilters += listOf("arm64-v8a", "armeabi-v7a", "x86_64") }
        versionCode = if (providers.gradleProperty("isolatedQa").orNull == "true") {
            providers.gradleProperty("qaVersionCode").orNull?.toInt() ?: 27
        } else 239
        versionName = "0.11.239"
        testInstrumentationRunner = providers.gradleProperty("qaRunner").orNull
            ?: "space.deytt.connect.SubscriptionReliabilityInstrumentation"
    }

    buildTypes {
        release {
            // Signing identity and APK policy are checked by scripts/release.py.
            // Keep this output unsigned instead of silently using a debug key.
            isDebuggable = false
            isJniDebuggable = false
            isMinifyEnabled = false
            proguardFiles(
                getDefaultProguardFile("proguard-android-optimize.txt"),
                "proguard-rules.pro",
            )
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    kotlinOptions {
        jvmTarget = "17"
    }

    packaging {
        jniLibs.useLegacyPackaging = true
        // AGP may retain native outputs from older builds of the upstream tools.
        jniLibs.excludes += setOf("**/libwg.so", "**/libwg-quick.so")
    }


}

dependencies {
    // GPL-3.0-or-later shared sing-box engine, pinned for reproducible builds.
    implementation("com.github.singbox-android:libbox:1.14.1")
    implementation(files(libXrayAndroidAar))
    implementation(project(":awg-tunnel"))
    implementation(project(":openflux-tunnel"))
    implementation(project(":l3ap-tunnel"))
    implementation("com.google.android.material:material:1.12.0")
    implementation("androidx.core:core-ktx:1.15.0")
    implementation("androidx.viewpager2:viewpager2:1.1.0")
    implementation("androidx.work:work-runtime-ktx:2.10.0")
    testImplementation("junit:junit:4.13.2")
    testImplementation("org.json:json:20240303")
}
