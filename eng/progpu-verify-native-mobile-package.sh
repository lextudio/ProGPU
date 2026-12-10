#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
package_version="${PROGPU_PACKAGE_VERSION:?PROGPU_PACKAGE_VERSION is required}"
package_output="${PROGPU_PACKAGE_OUTPUT:-${repo_root}/artifacts/packages-mobile/Release}"
android_package="${package_output}/ProGPU.Android.${package_version}.nupkg"
dawn_android_package="${package_output}/ProGPU.Backend.Dawn.Android.${package_version}.nupkg"
ios_package="${package_output}/ProGPU.iOS.${package_version}.nupkg"

for package in "${android_package}" "${dawn_android_package}" "${ios_package}"; do
  [[ -f "${package}" ]] || {
    echo "Mobile package is missing: ${package}" >&2
    exit 1
  }
done

android_entries=(
  buildTransitive/ProGPU.Android.targets
  build/native/android/BUILD-MANIFEST.txt
  runtimes/android-arm64/native/libprogpu_native_dawn.so
  runtimes/android-x64/native/libprogpu_native_dawn.so)
dawn_android_entries=(
  buildTransitive/ProGPU.Backend.Dawn.Android.targets
  buildTransitive/dawn-android/BUILD-MANIFEST.txt
  buildTransitive/dawn-android/licenses/LICENSE
  buildTransitive/dawn-android/lib/arm64-v8a/libwebgpu_dawn.so
  buildTransitive/dawn-android/lib/x86_64/libwebgpu_dawn.so)
ios_entries=(
  buildTransitive/ProGPU.iOS.targets
  build/native/ios/BUILD-MANIFEST.txt
  runtimes/ios/native/progpu_native_dawn.xcframework/Info.plist
  runtimes/ios/native/progpu_native_dawn.xcframework/ios-arm64/libprogpu_native_dawn.a
  runtimes/ios/native/progpu_native_dawn.xcframework/ios-arm64_x86_64-simulator/libprogpu_native_dawn.a)

for entry in "${android_entries[@]}"; do
  unzip -Z1 "${android_package}" | grep -Fx "${entry}" >/dev/null || {
    echo "ProGPU.Android is missing ${entry}." >&2
    exit 1
  }
done
for entry in "${dawn_android_entries[@]}"; do
  unzip -Z1 "${dawn_android_package}" | grep -Fx "${entry}" >/dev/null || {
    echo "ProGPU.Backend.Dawn.Android is missing ${entry}." >&2
    exit 1
  }
done
if ! unzip -p "${android_package}" '*.nuspec' |
    grep -Fq 'id="ProGPU.Backend.Dawn.Android"'; then
  echo "ProGPU.Android does not depend on ProGPU.Backend.Dawn.Android." >&2
  exit 1
fi
# A second copy inside ProGPU.Android could not be replaced by the application.
android_library="$(mktemp -d)"
trap 'rm -rf "${android_library}"' EXIT
unzip -q "${android_package}" 'lib/*.aar' -d "${android_library}"
while IFS= read -r -d '' archive; do
  if unzip -Z1 "${archive}" | grep -F 'libwebgpu_dawn.so' >/dev/null; then
    echo "ProGPU.Android embeds libwebgpu_dawn.so in $(basename "${archive}")." >&2
    exit 1
  fi
done < <(find "${android_library}" -name '*.aar' -print0)
for entry in "${ios_entries[@]}"; do
  unzip -Z1 "${ios_package}" | grep -Fx "${entry}" >/dev/null || {
    echo "ProGPU.iOS is missing ${entry}." >&2
    exit 1
  }
done
for package in "${android_package}" "${ios_package}"; do
  if ! unzip -p "${package}" '*.nuspec' |
      grep -Fq 'id="ProGPU.Backend.Native"'; then
    echo "$(basename "${package}") does not depend on ProGPU.Backend.Native." >&2
    exit 1
  fi
done

echo "Verified packaged Android and iOS provider-resolved C++ renderer assets and the Android Dawn provider."
