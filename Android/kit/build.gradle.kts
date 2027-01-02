plugins {
    alias(libs.plugins.kotlin.jvm)
    alias(libs.plugins.kotlin.serialization)
}

kotlin {
    jvmToolchain(17)
    compilerOptions {
        allWarningsAsErrors = true
        optIn.add("kotlinx.serialization.ExperimentalSerializationApi")
    }
}

dependencies {
    api(libs.serialization)
    api(libs.coroutines.core)
    api(libs.okhttp)
    // Führt Plugins aus. Apache-2.0, darin QuickJS (MIT).
    implementation(libs.quickjs)
    testImplementation(libs.junit)
    testImplementation(libs.coroutines.test)
}
