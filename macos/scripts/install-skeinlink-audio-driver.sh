#!/bin/zsh
set -euo pipefail

project_root=${0:A:h:h}
source_driver="$project_root/.build/audio-driver/SkeinLinkAndroidMicrophone.driver"
destination='/Library/Audio/Plug-Ins/HAL/SkeinLinkAndroidMicrophone.driver'

if [[ ! -d "$source_driver" ]]; then
    echo "Build the driver first: scripts/build-skeinlink-audio-driver.sh" >&2
    exit 1
fi

echo "Installing $destination (administrator password required)"
sudo ditto "$source_driver" "$destination"
sudo chown -R root:wheel "$destination"
sudo killall -9 coreaudiod
echo "Installed. Verify 'Skein Link Android Microphone' in Audio MIDI Setup."
