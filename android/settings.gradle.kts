pluginManagement {
    repositories {
        google()
        mavenCentral()
        gradlePluginPortal()
    }
}

dependencyResolutionManagement {
    repositoriesMode.set(RepositoriesMode.FAIL_ON_PROJECT_REPOS)
    repositories {
        google()
        mavenCentral()
        exclusiveContent {
            forRepository { maven { url = uri("https://jitpack.io") } }
            filter { includeGroup("com.github.singbox-android") }
        }
    }
}

rootProject.name = "deytt-connect"
include(":app")
include(":awg-tunnel")
include(":openflux-tunnel")
include(":l3ap-tunnel")

project(":app").projectDir = file("../app")
project(":awg-tunnel").projectDir = file("../awg-tunnel")
project(":openflux-tunnel").projectDir = file("../openflux-tunnel")
project(":l3ap-tunnel").projectDir = file("../l3ap-tunnel")
