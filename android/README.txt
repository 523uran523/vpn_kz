VK Tunnel — Android reference 0.1.6

Package: local.kzvk.android
versionName: 0.1.6
versionCode: 7
ABI: arm64-v8a
minSdk: 26

APK:
  Releases\0.1.6\VK-Tunnel-0.1.6-arm64.apk
SHA256:
  20626D180BDD469F1B47EE0B1C5DE25888D9BC08DFF0CE87EF1910864AD17890

KZ and VK profiles are already imported on the owner's phone. The agent did
not start the phone VPN. The owner performs the live test.

Current source: phone-app, native. The .tools toolchain, Transport/toolchain
(Go 1.26.9), and Go module cache are installed on C: and ready for build.
scrcpy 5.0.1/adb are installed separately for screen mirroring and are not part
of the build toolchain. Development signing key: .private (do not publish).
Old 0.1.0/0.1.1 APKs and the .build cache were removed; see
../Context/HISTORY.md.

Do not put private keys, cookies, vk_call_url, or full profiles into this file
or into Git.
