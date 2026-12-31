#!/bin/zsh
set -euo pipefail

project_root=${0:A:h:h}
output_dir="$project_root/.build/audio-driver"
output_driver="$output_dir/SkeinLinkAndroidMicrophone.driver"
output_binary="$output_driver/Contents/MacOS/SkeinLinkAndroidMicrophone"
if [[ -x "$output_binary" && "$output_binary" -nt "$project_root/scripts/SkeinLinkAudioDriver.patch" && "$output_binary" -nt "$0" ]]; then
    echo "$output_driver"
    exit 0
fi
sample_url='https://docs-assets.developer.apple.com/published/430ad6501f6f/CreatingAnAudioServerDriverPlugIn.zip'
sample_sha256='860334dfa9e83f2afb749a890ca5a79fc7d3d572d4e116ff9242bec458be4cb0'
work_dir=$(mktemp -d "${TMPDIR:-/tmp}/skeinlink-audio-driver.XXXXXX")
trap 'find "$work_dir" -depth -delete' EXIT

curl -L --fail --silent --show-error "$sample_url" -o "$work_dir/sample.zip"
actual_sha256=$(shasum -a 256 "$work_dir/sample.zip" | awk '{print $1}')
if [[ "$actual_sha256" != "$sample_sha256" ]]; then
    echo "Unexpected Apple sample checksum: $actual_sha256" >&2
    exit 1
fi

signing_identity="${EXPANDED_CODE_SIGN_IDENTITY:--}"

# Номер драйвера меняется вместе с патчем.
driver_version=$(( 0x$(shasum -a 256 "$project_root/scripts/SkeinLinkAudioDriver.patch" | cut -c1-7) ))

mkdir "$work_dir/source"
unzip -q "$work_dir/sample.zip" -d "$work_dir/source"
patch -d "$work_dir/source" -p1 < "$project_root/scripts/SkeinLinkAudioDriver.patch"

mkdir -p "$output_dir"
/usr/bin/env -i \
    HOME="$HOME" \
    PATH="/usr/bin:/bin:/usr/sbin:/sbin" \
    TMPDIR="${TMPDIR:-/tmp}" \
    DEVELOPER_DIR="${DEVELOPER_DIR:-/Applications/Xcode.app/Contents/Developer}" \
    /usr/bin/xcodebuild \
    -project "$work_dir/source/NullAudio.xcodeproj" \
    -configuration Release \
    -target NullAudio \
    CONFIGURATION_BUILD_DIR="$output_dir" \
    PRODUCT_NAME=SkeinLinkAndroidMicrophone \
    PRODUCT_BUNDLE_IDENTIFIER=com.skeinlink.mac.AndroidMicrophone \
    CURRENT_PROJECT_VERSION="$driver_version" \
    MACOSX_DEPLOYMENT_TARGET=13.0 \
    CODE_SIGN_STYLE=Manual \
    CODE_SIGN_IDENTITY="$signing_identity" \
    DEVELOPMENT_TEAM="${DEVELOPMENT_TEAM:-}" \
    build

/usr/bin/plutil -replace CFBundleVersion -string "$driver_version" "$output_driver/Contents/Info.plist"
/usr/bin/codesign --force --sign "$signing_identity" "$output_driver" >/dev/null 2>&1

echo "$output_driver"
