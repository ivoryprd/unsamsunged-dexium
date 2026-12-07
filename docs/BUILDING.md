# Building and testing

## Phone app

Requirements: JDK 17 and the Android SDK (platform 36).

```bash
cd android
./gradlew :app:assembleRelease    # app/build/outputs/apk/release/app-release.apk
./gradlew :protocol:test :app:testDebugUnitTest
```

Release builds are signed with the debug key so they install directly. Use your own key to
publish them.

## PC client

Requirements: CMake 3.16+, a C++17 compiler, SDL2 and FFmpeg (libavcodec, libavutil) development
files, and pkg-config.

**Linux**

```bash
sudo apt install cmake ninja-build pkg-config libsdl2-dev libavcodec-dev libavutil-dev
cmake -S pc -B pc/build -G Ninja && cmake --build pc/build
```

**Windows** (MSYS2, UCRT64 shell)

```bash
pacman -S mingw-w64-ucrt-x86_64-{gcc,cmake,ninja,pkgconf,SDL2,ffmpeg}
cmake -S pc -B pc/build -G Ninja && cmake --build pc/build
```

Copy the DLLs that `ldd pc/build/dexium.exe` lists from `/ucrt64/bin` next to `dexium.exe`,
along with `adb.exe`, `AdbWinApi.dll` and `AdbWinUsbApi.dll` from Android platform-tools, and
`dexium.apk`. CI builds this package; see [.github/workflows/build.yml](../.github/workflows/build.yml).

**macOS**

```bash
brew install cmake ninja pkg-config sdl2 ffmpeg
cmake -S pc -B pc/build -G Ninja && cmake --build pc/build
```

## Tests

```bash
ctest --test-dir pc/build                       # crypto against RFC and JDK vectors
cd android && ./gradlew :fakephone:installDist  # the simulated phone
pc/tests/e2e.sh                                 # end-to-end, headless (needs ffmpeg with libx264/libx265/libopus)
```

`e2e.sh` runs the real PC client against `android/fakephone`, a JVM program that speaks the
protocol and streams prepared H.264/H.265 and Opus. It covers pairing (right and wrong code),
encrypted sessions found by discovery, USB-style token sessions through a stand-in `adb`,
refused tokens and unknown phones. In each session the client decodes video and audio, sends every
kind of input, checks the clipboard round trip and asks for a resize.
