cmake_minimum_required(VERSION 3.22.1)
project("DeyttL3ap")

set(L3AP_GO_OUTPUT "${CMAKE_LIBRARY_OUTPUT_DIRECTORY}/libl3ap_jni.so")
set(L3AP_PRECOMPILED "${CMAKE_CURRENT_SOURCE_DIR}/../../../../app/src/main/jniLibs/${ANDROID_ABI}/libl3ap_jni.so")
if(EXISTS "${L3AP_PRECOMPILED}")
    configure_file("${L3AP_PRECOMPILED}" "${L3AP_GO_OUTPUT}" COPYONLY)
    add_custom_target(libl3ap_jni.so)
elseif(EXISTS "${L3AP_GO_OUTPUT}")
    add_custom_target(libl3ap_jni.so)
else()
    if(NOT L3AP_GO_EXECUTABLE OR L3AP_GO_EXECUTABLE STREQUAL "go")
        find_program(L3AP_GO_EXECUTABLE go REQUIRED)
    endif()
    if(ANDROID_ABI STREQUAL "arm64-v8a")
        set(L3AP_GO_ARCH arm64)
    elseif(ANDROID_ABI STREQUAL "armeabi-v7a")
        set(L3AP_GO_ARCH arm)
    elseif(ANDROID_ABI STREQUAL "x86_64")
        set(L3AP_GO_ARCH amd64)
    else()
        message(FATAL_ERROR "Unsupported l3ap ABI ${ANDROID_ABI}")
    endif()
    set(L3AP_GO_SOURCE "${CMAKE_CURRENT_SOURCE_DIR}/../go")
    set(L3AP_CORE "${CMAKE_CURRENT_SOURCE_DIR}/../../../../third_party/l3ap-core")
    set(DEYTT_GOTMP "${CMAKE_BINARY_DIR}/gotmp")
    set(DEYTT_GOCACHE "${CMAKE_BINARY_DIR}/gocache")
    set(DEYTT_GOPATH "${CMAKE_BINARY_DIR}/gopath")
    file(MAKE_DIRECTORY "${DEYTT_GOTMP}")
    file(MAKE_DIRECTORY "${DEYTT_GOCACHE}")
    file(MAKE_DIRECTORY "${DEYTT_GOPATH}")
    file(GLOB_RECURSE L3AP_GO_INPUTS CONFIGURE_DEPENDS "${L3AP_GO_SOURCE}/*.go" "${L3AP_GO_SOURCE}/*.c" "${L3AP_GO_SOURCE}/*.h" "${L3AP_CORE}/*.go")
    add_custom_command(OUTPUT "${L3AP_GO_OUTPUT}"
        COMMAND "${CMAKE_COMMAND}" -E env
            "TMP=${DEYTT_GOTMP}"
            "TEMP=${DEYTT_GOTMP}"
            "GOTMPDIR=${DEYTT_GOTMP}"
            "GOCACHE=${DEYTT_GOCACHE}"
            "GOPATH=${DEYTT_GOPATH}"
            GOOS=android "GOARCH=${L3AP_GO_ARCH}" GOARM=7 CGO_ENABLED=1
            "CC=${CMAKE_C_COMPILER}"
            "CGO_CFLAGS=--target=${CMAKE_C_COMPILER_TARGET} --sysroot=${CMAKE_SYSROOT}"
            "CGO_LDFLAGS=--target=${CMAKE_C_COMPILER_TARGET} --sysroot=${CMAKE_SYSROOT} -Wl,-z,max-page-size=16384 -Wl,-soname,libl3ap_jni.so"
            "${L3AP_GO_EXECUTABLE}" build -trimpath -buildvcs=false -buildmode=c-shared
            -ldflags=-buildid= -o "${L3AP_GO_OUTPUT}" .
        WORKING_DIRECTORY "${L3AP_GO_SOURCE}"
        DEPENDS ${L3AP_GO_INPUTS} "${L3AP_CORE}/go.mod" "${L3AP_CORE}/go.sum"
        VERBATIM)
    add_custom_target(libl3ap_jni.so DEPENDS "${L3AP_GO_OUTPUT}")
endif()
