# ProGPU.Backend.Dawn.Android

The WebGPU provider of ProGPU on Android: `libwebgpu_dawn.so` for `arm64-v8a` and
`x86_64`, built by `eng/build-webgpu-dawn-android.sh` from the Dawn commit named in
`buildTransitive/dawn-android/BUILD-MANIFEST.txt`. It needs Android API 30 and Vulkan.

`ProGPU.Android` depends on this package, so an application needs no reference of its
own. To use another build of the same ABI, set `ProGpuDawnAndroidRoot` to the output of
that script; the libraries of this package are then not added to the application.

Dawn and the libraries linked into it keep their own licenses; they are in
`buildTransitive/dawn-android/licenses/`.
