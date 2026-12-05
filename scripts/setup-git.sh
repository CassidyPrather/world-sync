#!/bin/sh
# Git settings a clone needs and git does not carry: run once per clone
# (again does no harm).
#
#   hooks       .githooks/pre-commit runs the fast checks before a commit.
#   unity-settings
#               a clean filter (see .gitattributes) that records two
#               settings of ProjectSettings.asset that the editor flips on
#               its own, whatever it last wrote:
#
#               legacyClampBlendShapeWeights as 0. The VRChat SDK sets it
#               after every script reload, and Avatar Optimizer, where it is
#               installed, clears it again two frames later and on leaving
#               play mode; Unity saves whichever it holds at the moment, so
#               without the filter that is a change to a committed file
#               every few saves. Recorded as 0 everywhere, a project without
#               Avatar Optimizer (which keeps 1) shows no change either.
#
#               iOS's automatic graphics API (m_Automatic, two lines under
#               "- m_BuildTarget: iOSSupport") as 0, which every project
#               commits. The editor turned it on during a session of builds
#               for Android and an upload (2026-12-04); what writes it is
#               not known. "iOSSupport" also heads an entry of another list
#               earlier in the file, which has no m_Automatic two lines on.
set -eu
cd "$(git rev-parse --show-toplevel)"

git config core.hooksPath .githooks
git config filter.unity-settings.clean \
    'sed -e "s/^\(  legacyClampBlendShapeWeights:\) 1/\1 0/" -e "/^  - m_BuildTarget: iOSSupport/{n;n;s/^\(    m_Automatic:\) 1/\1 0/;}"'
git config filter.unity-settings.smudge cat

echo "setup-git: hooks and filters configured"
