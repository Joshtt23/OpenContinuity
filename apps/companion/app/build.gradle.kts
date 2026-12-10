plugins {
  alias(libs.plugins.android.application)
  alias(libs.plugins.compose.compiler)
}

android {
  namespace = "dev.galaxypersonal.companion"
  compileSdk { version = release(37) { minorApiLevel = 0 } }
  defaultConfig {
    applicationId = "dev.galaxypersonal.companion"
    minSdk = 31
    targetSdk = 37
    versionCode = 1
    versionName = "0.1"
  }
  buildTypes {
    release {
      isMinifyEnabled = false
    }
  }
  compileOptions {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
  }
  buildFeatures {
    compose = true
    buildConfig = false
  }
}

kotlin {
  jvmToolchain(17)
}

dependencies {
  implementation(platform(libs.androidx.compose.bom))
  implementation(libs.androidx.core.ktx)
  implementation(libs.androidx.lifecycle.runtime.ktx)
  implementation(libs.androidx.lifecycle.runtime.compose)
  implementation(libs.androidx.activity.compose)
  implementation(libs.androidx.compose.ui)
  implementation(libs.androidx.compose.material3)
  // Control Deck tile icons (version from the Compose BOM)
  implementation(libs.androidx.compose.material.icons.extended)
  // the link to the PC (TLS WebSocket, certificate pinned to the fingerprint from the pairing QR code)
  implementation(libs.okhttp)
  // camera for the PC (Take Photo / webcam): CameraX
  implementation(libs.androidx.camera.core)
  implementation(libs.androidx.camera.camera2)
  implementation(libs.androidx.camera.lifecycle)
  implementation(libs.androidx.camera.view)
  // QR scanning through Google Play services: no camera permission for this app
  implementation(libs.play.code.scanner)
  testImplementation(libs.junit)
  testImplementation("org.json:json:20240303")
}
