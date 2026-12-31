plugins { id("com.android.library") }

android {
    namespace = "space.deytt.l3ap"
    compileSdk = 35
    ndkVersion = "26.1.10909125"
    defaultConfig {
        minSdk = 24
        consumerProguardFiles("consumer-rules.pro")
        ndk { abiFilters += listOf("arm64-v8a") }
        externalNativeBuild {
            cmake {
                arguments("-DL3AP_GO_EXECUTABLE=${providers.gradleProperty("l3apGoExecutable").orNull ?: providers.environmentVariable("L3AP_GO_EXECUTABLE").orNull ?: "go"}")
                targets("libl3ap_jni.so")
            }
        }
    }
    externalNativeBuild { cmake { path = file("src/main/cpp/CMakeLists.txt"); version = "3.22.1" } }
    compileOptions { sourceCompatibility = JavaVersion.VERSION_17; targetCompatibility = JavaVersion.VERSION_17 }
}

dependencies { testImplementation("junit:junit:4.13.2") }
