#!/usr/bin/env bash
# Build UxPlay (AirPlay mirror receiver, GPL-3.0) as a command-line uxplay.exe
# and stage it as a self-contained folder for the Mo baile app.
#
# Runs inside an MSYS2 shell: UCRT64 (x64) or CLANGARM64 (arm64, untested).
#
#   build_uxplay.sh [--install-deps] [OUT_DIR]
#
#   OUT_DIR        staged folder (default: ./build/uxplay/uxplay-<tag>-<arch>)
#   --install-deps run pacman for the packages below (local use; CI installs
#                  them with msys2/setup-msys2 instead)
#   WORK_DIR env   scratch dir for the clone and the build (default ./build/uxplay/work)
#
# Output layout (flat; everything next to uxplay.exe):
#   uxplay.exe, gst-plugin-scanner.exe, *.dll   exe + every non-system DLL (recursive)
#   lib/gstreamer-1.0/libgst*.dll               only the plugins UxPlay uses
#   LICENSE (GPL-3.0 from UxPlay), SOURCE.txt   provenance: tag, SHA, package versions
#
# The launcher must set (paths relative to the staged folder <D>):
#   GST_PLUGIN_SYSTEM_PATH=<D>\lib\gstreamer-1.0   (replaces the default system path)
#   GST_PLUGIN_PATH=<D>\lib\gstreamer-1.0
#   GST_PLUGIN_SCANNER=<D>\gst-plugin-scanner.exe
#   GST_REGISTRY=<writable dir>\gst-registry-<version>.bin
# DNS-SD: uxplay.exe calls LoadLibrary("dnssd.dll") at runtime, so the Apple
# Bonjour service (System32\dnssd.dll) must be installed on the machine. It is
# not shipped here.
set -euo pipefail

UXPLAY_URL="https://github.com/FDH2/UxPlay.git"
UXPLAY_TAG="v1.73.7"
UXPLAY_SHA="df67c212a433cf6dda3676dd40c097900d24e645"

# dns_sd.h (Apache-2.0) from Apple's open-source mDNSResponder, pinned by commit + hash.
MDNS_SHA="641cdf73ef46e1824895cbc44ad8ac7647da2479"   # tag mDNSResponder-2881.120.11
DNS_SD_H_URL="https://raw.githubusercontent.com/apple-oss-distributions/mDNSResponder/${MDNS_SHA}/mDNSShared/dns_sd.h"
DNS_SD_H_SHA256="5d0ca50f207f6eb02e09d743f9b65d2ade65e8f81862dcd3703845b4fe87a9c1"

# Plugins UxPlay needs for mirroring (h264/h265), AAC/ALAC audio and HLS.
GST_PLUGINS=(
  app coreelements playback typefindfunctions autodetect
  videoparsersbad libav videoconvertscale videofilter d3d11 d3d12
  audioconvert audioresample volume level audioparsers wasapi2 wasapi directsound
)

INSTALL_DEPS=0
if [[ "${1:-}" == "--install-deps" ]]; then INSTALL_DEPS=1; shift; fi

: "${MSYSTEM:?run this inside an MSYS2 UCRT64 (or CLANGARM64) shell}"
: "${MINGW_PREFIX:?MINGW_PREFIX not set: run inside an MSYS2 UCRT64 shell}"
case "$MSYSTEM" in
  UCRT64)     ARCH=x64;   PKG_PREFIX=mingw-w64-ucrt-x86_64;    DLLTOOL_MACHINE=i386:x86-64 ;;
  CLANGARM64) ARCH=arm64; PKG_PREFIX=mingw-w64-clang-aarch64; DLLTOOL_MACHINE=arm64 ;;
  *) echo "unsupported MSYSTEM=$MSYSTEM (use UCRT64 or CLANGARM64)" >&2; exit 2 ;;
esac

ROOT="$(pwd)"
OUT_DIR="${1:-$ROOT/build/uxplay/uxplay-${UXPLAY_TAG}-${ARCH}}"
WORK_DIR="${WORK_DIR:-$ROOT/build/uxplay/work}"
OUT_DIR="$(mkdir -p "$OUT_DIR" && cd "$OUT_DIR" && pwd)"
WORK_DIR="$(mkdir -p "$WORK_DIR" && cd "$WORK_DIR" && pwd)"

PACKAGES=(git
  "$PKG_PREFIX-cmake" "$PKG_PREFIX-ninja" "$PKG_PREFIX-cc" "$PKG_PREFIX-pkgconf"
  "$PKG_PREFIX-libplist" "$PKG_PREFIX-openssl" "$PKG_PREFIX-gstreamer"
  "$PKG_PREFIX-gst-plugins-base" "$PKG_PREFIX-gst-plugins-good"
  "$PKG_PREFIX-gst-plugins-bad" "$PKG_PREFIX-gst-libav")
if (( INSTALL_DEPS )); then
  pacman -S --needed --noconfirm "${PACKAGES[@]}"
fi

log() { printf '==> %s\n' "$*"; }

# --- 1. source at the pinned tag + commit -----------------------------------
SRC="$WORK_DIR/UxPlay"
if [[ -d "$SRC/.git" ]] && [[ "$(git -C "$SRC" rev-parse HEAD)" == "$UXPLAY_SHA" ]]; then
  log "reusing clone at $UXPLAY_SHA"
else
  rm -rf "$SRC"
  log "cloning $UXPLAY_URL $UXPLAY_TAG"
  git -c advice.detachedHead=false clone --quiet --depth 1 --branch "$UXPLAY_TAG" "$UXPLAY_URL" "$SRC"
fi
GOT_SHA="$(git -C "$SRC" rev-parse HEAD)"
if [[ "$GOT_SHA" != "$UXPLAY_SHA" ]]; then
  echo "tag $UXPLAY_TAG points to $GOT_SHA, expected $UXPLAY_SHA: refusing to build" >&2
  exit 1
fi

# --- 2. DNS-SD build inputs: dns_sd.h + an import lib generated from a .def ---
# UxPlay's lib/CMakeLists.txt wants $BONJOUR_SDK_HOME/Include/dns_sd.h and
# $BONJOUR_SDK_HOME/Lib/x64/dnssd.lib. lib/dnssd.c resolves every DNS-SD symbol
# with LoadLibrary/GetProcAddress, so the import lib only has to exist: it is
# built from a .def (no Apple SDK, no binary from this machine needed).
SDK="$WORK_DIR/dnssd-sdk"
mkdir -p "$SDK/Include" "$SDK/Lib/x64"
if ! echo "$DNS_SD_H_SHA256  $SDK/Include/dns_sd.h" | sha256sum -c --status 2>/dev/null; then
  log "fetching dns_sd.h ($MDNS_SHA)"
  /usr/bin/curl -sSfL -o "$SDK/Include/dns_sd.h" "$DNS_SD_H_URL"
  echo "$DNS_SD_H_SHA256  $SDK/Include/dns_sd.h" | sha256sum -c --status \
    || { echo "dns_sd.h hash mismatch" >&2; exit 1; }
fi
cat > "$SDK/dnssd.def" <<'EOF'
LIBRARY dnssd.dll
EXPORTS
DNSServiceRegister
DNSServiceRefDeallocate
DNSServiceRefSockFD
DNSServiceProcessResult
TXTRecordCreate
TXTRecordSetValue
TXTRecordGetLength
TXTRecordGetBytesPtr
TXTRecordDeallocate
EOF
dlltool -m "$DLLTOOL_MACHINE" -d "$SDK/dnssd.def" -l "$SDK/Lib/x64/dnssd.lib"
export BONJOUR_SDK_HOME="$SDK"

# --- 3. configure + build ----------------------------------------------------
BUILD="$WORK_DIR/build-$ARCH"
log "configuring ($MSYSTEM)"
cmake -S "$SRC" -B "$BUILD" -G Ninja \
  -DCMAKE_BUILD_TYPE=Release -DNO_X11_DEPS=ON -DNO_MARCH_NATIVE=ON
log "building"
cmake --build "$BUILD" --parallel
EXE="$BUILD/uxplay.exe"
[[ -f "$EXE" ]] || { echo "uxplay.exe not produced" >&2; exit 1; }

# --- 4. stage ----------------------------------------------------------------
log "staging into $OUT_DIR"
rm -rf "$OUT_DIR"
mkdir -p "$OUT_DIR/lib/gstreamer-1.0"
cp "$EXE" "$OUT_DIR/"
strip --strip-unneeded "$OUT_DIR/uxplay.exe" || true
cp "$MINGW_PREFIX/libexec/gstreamer-1.0/gst-plugin-scanner.exe" "$OUT_DIR/"
for p in "${GST_PLUGINS[@]}"; do
  f="$MINGW_PREFIX/lib/gstreamer-1.0/libgst$p.dll"
  [[ -f "$f" ]] || { echo "missing GStreamer plugin $p ($f)" >&2; exit 1; }
  cp "$f" "$OUT_DIR/lib/gstreamer-1.0/"
done

# Recursive DLL closure. Same result as `ldd` but read statically from the PE
# import tables (objdump), so it also works for arm64 and never loads a DLL.
# Any import that is not in $MINGW_PREFIX/bin is a Windows system DLL.
declare -A SEEN=()
QUEUE=("$OUT_DIR/uxplay.exe" "$OUT_DIR/gst-plugin-scanner.exe" "$OUT_DIR"/lib/gstreamer-1.0/*.dll)
while ((${#QUEUE[@]})); do
  f="${QUEUE[0]}"; QUEUE=("${QUEUE[@]:1}")
  while IFS= read -r dll; do
    key="${dll,,}"
    [[ -n "${SEEN[$key]:-}" ]] && continue
    SEEN[$key]=1
    src="$(find "$MINGW_PREFIX/bin" -maxdepth 1 -iname "$dll" -print -quit)"
    if [[ -n "$src" ]]; then
      cp "$src" "$OUT_DIR/"
      QUEUE+=("$OUT_DIR/$(basename "$src")")
    fi
  done < <(objdump -p "$f" | sed -n 's/^[[:space:]]*DLL Name: //p' | tr -d '\r')
done

# Cross-check with ldd (x64 only): nothing may resolve outside the staged dir
# and System32/WinSxS.
if [[ "$ARCH" == x64 ]] && command -v ldd >/dev/null; then
  leaks="$(cd "$OUT_DIR" && ldd uxplay.exe lib/gstreamer-1.0/*.dll 2>/dev/null \
    | awk '/=>/ {print $3}' | grep -i -E "$(cygpath -u "$MINGW_PREFIX")/" | sort -u || true)"
  if [[ -n "$leaks" ]]; then
    echo "DLLs still resolved from $MINGW_PREFIX (not staged):" >&2; echo "$leaks" >&2; exit 1
  fi
fi

cp "$SRC/LICENSE" "$OUT_DIR/LICENSE"
{
  echo "UxPlay $UXPLAY_TAG ($UXPLAY_URL)"
  echo "commit $UXPLAY_SHA"
  echo "license GPL-3.0 (see LICENSE); source: ${UXPLAY_URL%.git}/tree/$UXPLAY_SHA"
  echo "dns_sd.h: apple-oss-distributions/mDNSResponder@$MDNS_SHA (Apache-2.0), sha256 $DNS_SD_H_SHA256"
  echo "built $(date -u +%Y-%m-%dT%H:%M:%SZ) in MSYS2 $MSYSTEM ($ARCH)"
  echo "cmake: -DCMAKE_BUILD_TYPE=Release -DNO_X11_DEPS=ON -DNO_MARCH_NATIVE=ON"
  echo "gstreamer plugins: ${GST_PLUGINS[*]}"
  echo
  echo "MSYS2 packages:"
  pacman -Q "${PACKAGES[@]:1}" $(pacman -Qq | grep -E "^$PKG_PREFIX-(gcc-libs|cc-libs|ffmpeg|glib2|openssl|libplist|orc|gst-)" | sort -u) 2>/dev/null | sort -u
  echo
  echo "runtime env (set by the launcher, <D> = this folder):"
  echo "  GST_PLUGIN_SYSTEM_PATH=<D>\\lib\\gstreamer-1.0"
  echo "  GST_PLUGIN_PATH=<D>\\lib\\gstreamer-1.0"
  echo "  GST_PLUGIN_SCANNER=<D>\\gst-plugin-scanner.exe"
  echo "  GST_REGISTRY=<writable dir>\\gst-registry.bin"
  echo "requires the Bonjour service (dnssd.dll in System32) for DNS-SD."
} > "$OUT_DIR/SOURCE.txt"

n_dll=$(find "$OUT_DIR" -maxdepth 1 -iname '*.dll' | wc -l)
log "done: $OUT_DIR ($n_dll DLLs, ${#GST_PLUGINS[@]} plugins, $(du -sh "$OUT_DIR" | cut -f1))"
