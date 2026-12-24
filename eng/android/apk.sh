#!/usr/bin/env bash
# Packs a gpu-cs app's Android library (published with -r linux-bionic-arm64 -p:NativeLib=Shared) into an APK with
# the SDK's build-tools alone: aapt2 for the manifest, the JDK's jar for the library, zipalign and apksigner with a
# debug key made beside the APK on first use. No Gradle.
#
#   eng/android/apk.sh <library.so> <package> <label> <out.apk> [manifest] [res] [java]
#
# An app that needs more than the AndroidManifest.xml beside this (a permission, other apps to see) passes its own,
# with the same @PACKAGE@, @LABEL@ and @LIB@ in it. One with resources of its own (an icon, an animation) passes
# their folder, and one with a Java class of its own (a service, which Android makes by name) the folder of its source.
# ANDROID_HOME names the SDK (its newest build-tools and platform are used); JAVA_HOME the JDK, else java on PATH.
set -euo pipefail

library=$1 package=$2 label=$3 apk=$4
manifest=${5:-$(dirname "$0")/AndroidManifest.xml} resources=${6:-} java=${7:-}
sdk=${ANDROID_HOME:?ANDROID_HOME names the Android SDK}
tools=$(ls -d "$sdk"/build-tools/* | sort -V | tail -1)
platform=$(ls -d "$sdk"/platforms/android-* | sort -V | tail -1)
bin=${JAVA_HOME:+$JAVA_HOME/bin/}
name=lib$(basename "$library" .so | tr '[:upper:]' '[:lower:]')
work=$(dirname "$apk")/apk-work
rm -rf "$work"
mkdir -p "$work/lib/arm64-v8a"

sed -e "s/@PACKAGE@/$package/" -e "s/@LABEL@/$label/" -e "s/@LIB@/${name#lib}/" \
  "$manifest" > "$work/AndroidManifest.xml"
compiled=()
if [ -n "$resources" ]; then
  "$tools/aapt2" compile --dir "$resources" -o "$work/resources.zip"
  compiled=("$work/resources.zip")
fi

"$tools/aapt2" link -o "$work/unsigned.apk" -I "$platform/android.jar" --manifest "$work/AndroidManifest.xml" \
  ${compiled[@]+"${compiled[@]}"}
cp "$library" "$work/lib/arm64-v8a/$name.so"
"${bin}jar" -u -M -f "$work/unsigned.apk" -C "$work" lib
if [ -n "$java" ]; then
  dexer=$tools/d8
  [ -f "$dexer.bat" ] && dexer=$dexer.bat # the SDK's for Windows
  find "$java" -name '*.java' -exec "${bin}javac" --release 11 -cp "$platform/android.jar" -d "$work/classes" {} +
  find "$work/classes" -name '*.class' -exec "$dexer" --lib "$platform/android.jar" --min-api 26 --output "$work" {} +
  "${bin}jar" -u -M -f "$work/unsigned.apk" -C "$work" classes.dex
fi

"$tools/zipalign" -f -P 16 4 "$work/unsigned.apk" "$work/aligned.apk"

key=$(dirname "$apk")/debug.keystore
if [ ! -f "$key" ]; then
  "${bin}keytool" -genkeypair -keystore "$key" -storepass android -keypass android -alias debug \
    -keyalg RSA -keysize 2048 -validity 10000 -dname "CN=gpu-cs debug" -noprompt
fi

signer=$tools/apksigner
[ -f "$signer.bat" ] && signer=$signer.bat # the SDK's for Windows
"$signer" sign --ks "$key" --ks-pass pass:android --key-pass pass:android --out "$apk" "$work/aligned.apk"
rm -rf "$work"
echo "$apk: $(wc -c < "$apk") bytes"
