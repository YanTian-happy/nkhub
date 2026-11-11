#!/usr/bin/env bash
set -euo pipefail
BASE="/f/nk_apk"
JDK="$BASE/jdk/jdk-17.0.21+9"
BT="$BASE/bt/android-14"
PLATFORM="$BASE/plat/android-34"
OUT="$BASE/out"
SRC="$BASE/src"
export JAVA_HOME="F:\\nk_apk\\jdk\\jdk-17.0.21+9"

rm -rf "$OUT"; mkdir -p "$OUT/gen" "$OUT/classes"
echo "[1] aapt2 compile"
"$BT/aapt2.exe" compile --dir "$SRC/res" -o "$OUT/res.zip"
echo "[2] aapt2 link (+assets)"
"$BT/aapt2.exe" link -o "$OUT/base.apk" -I "$PLATFORM/android.jar" \
  --manifest "$SRC/AndroidManifest.xml" --java "$OUT/gen" \
  -A "$SRC/assets" \
  --min-sdk-version 21 --target-sdk-version 34 "$OUT/res.zip"
echo "[3] javac"
"$JDK/bin/javac.exe" -encoding UTF-8 -source 8 -target 8 -nowarn \
  -bootclasspath "$PLATFORM/android.jar" -classpath "$PLATFORM/android.jar" \
  -d "$OUT/classes" $(find "$SRC/java" "$OUT/gen" -name '*.java')
echo "[4] d8"
"$BT/d8.bat" --lib "$PLATFORM/android.jar" --min-api 21 --output "$OUT" \
  $(find "$OUT/classes" -name '*.class')
echo "[5] package"
cd "$OUT"
cp base.apk unsigned.apk
"$JDK/bin/jar.exe" uf unsigned.apk classes.dex
"$BT/zipalign.exe" -f 4 unsigned.apk aligned.apk
echo "[6] sign"
KS="$BASE/nkhub.keystore"
if [ ! -f "$KS" ]; then
  "$JDK/bin/keytool.exe" -genkeypair -keystore "$KS" -alias nkhub \
    -keyalg RSA -keysize 2048 -validity 10000 -storepass nkhub123 -keypass nkhub123 \
    -dname "CN=NkHub, OU=Mobile, O=NkHub, L=CN, C=CN" >/dev/null 2>&1
fi
"$BT/apksigner.bat" sign --ks "$KS" --ks-pass pass:nkhub123 --key-pass pass:nkhub123 \
  --out "$OUT/nkhub-mobile.apk" "$OUT/aligned.apk"
"$BT/apksigner.bat" verify "$OUT/nkhub-mobile.apk"
echo; ls -lh "$OUT/nkhub-mobile.apk"
