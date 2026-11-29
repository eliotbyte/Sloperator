#!/usr/bin/env bash
# Runs the Linux backend's tests (LinuxPlatformTests) against a virtual X server: Xvfb with Openbox
# as the window manager (for EWMH's window list) and xterm to type into. Meant for a throwaway
# container, from the repository's root, e.g. on Windows with Docker Desktop:
#   docker run --rm -v "${PWD}:/repo:ro" mcr.microsoft.com/dotnet/sdk:10.0 bash /repo/scripts/linux-x11-test.sh
set -euo pipefail

export DEBIAN_FRONTEND=noninteractive
apt-get update -qq
apt-get install -y -qq --no-install-recommends xvfb openbox xterm x11-xserver-utils \
    libx11-6 libxtst6 libxrandr2 libxfixes3 libfontconfig1 locales >/dev/null

# A copy without the Windows build output, so nothing is written into the mounted repository.
mkdir -p /work
(cd /repo && tar --exclude=./.git --exclude='*/bin' --exclude='*/obj' -cf - .) | tar -xf - -C /work
cd /work

export DISPLAY=:99
Xvfb :99 -screen 0 1280x800x24 >/dev/null 2>&1 &
sleep 1
openbox >/dev/null 2>&1 &
sleep 1

dotnet test tests/Sloperator.Core.Tests/Sloperator.Core.Tests.csproj --filter "FullyQualifiedName~LinuxPlatformTests" "$@"
