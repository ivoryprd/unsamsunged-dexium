// A desktop stand-in for the phone engine: speaks the real protocol and streams a prepared
// H.264/H.265 file plus a test tone, so the PC client can be tested end-to-end without a phone.
plugins {
    application
}

java {
    sourceCompatibility = JavaVersion.VERSION_11
    targetCompatibility = JavaVersion.VERSION_11
}

dependencies {
    implementation(project(":protocol"))
}

application {
    mainClass.set("com.dexium.fakephone.FakePhone")
}
