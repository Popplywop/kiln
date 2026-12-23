#!/bin/sh
# Installs, updates or removes Kiln, a terminal IDE for SQL Server. For one user: no root, nothing outside the install directory.
#
#   curl -fsSL https://raw.githubusercontent.com/Popplywop/kiln/main/install.sh | sh
#   curl -fsSL https://raw.githubusercontent.com/Popplywop/kiln/main/install.sh | sh -s -- --uninstall
#
# KILN_VERSION       version to install, such as 0.1.0 (default: the latest release)
# KILN_INSTALL_DIR   where the program goes (default: ~/.local/bin)
# KILN_DOWNLOAD_URL  directory to download the release files from, for a mirror or a test

set -eu

fail() {
    printf 'kiln install: %s\n' "$1" >&2
    exit 1
}

usage() {
    cat <<'TEXT'
install.sh [--version X.Y.Z] [--dir DIRECTORY] [--uninstall]

Installs the latest Kiln to ~/.local/bin, or updates the one there. --uninstall removes the program and keeps the
settings and saved connections in ~/.config/kiln.
TEXT
}

download() {
    if command -v curl >/dev/null 2>&1; then
        curl -fsSL -o "$2" "$1"
    elif command -v wget >/dev/null 2>&1; then
        wget -qO "$2" "$1"
    else
        fail 'curl or wget is needed.'
    fi || fail "could not download $1"
}

# Called on the last line, so a download of this script that is cut short does nothing.
main() {
    version=${KILN_VERSION:-}
    dir=${KILN_INSTALL_DIR:-$HOME/.local/bin}
    uninstall=
    while [ $# -gt 0 ]; do
        case $1 in
            --version) [ $# -gt 1 ] || fail '--version needs a value.'; version=$2; shift ;;
            --dir) [ $# -gt 1 ] || fail '--dir needs a value.'; dir=$2; shift ;;
            --uninstall) uninstall=yes ;;
            -h | --help) usage; return ;;
            *) fail "unknown option $1 (see --help)" ;;
        esac
        shift
    done

    if [ -n "$uninstall" ]; then
        [ -e "$dir/kiln" ] || fail "there is no $dir/kiln."
        rm -f "$dir/kiln"
        printf 'Removed %s. Settings and saved connections are still in ~/.config/kiln.\n' "$dir/kiln"
        return
    fi

    case $(uname -s)/$(uname -m) in
        Linux/x86_64 | Linux/amd64) ;;
        *) fail "there is no Kiln binary for $(uname -s) $(uname -m), only Linux x86_64 and Windows. Building it is in the README: https://github.com/Popplywop/kiln#building" ;;
    esac

    releases=https://github.com/Popplywop/kiln/releases
    if [ -n "${KILN_DOWNLOAD_URL:-}" ]; then url=$KILN_DOWNLOAD_URL
    elif [ -n "$version" ]; then url=$releases/download/v${version#v}
    else url=$releases/latest/download
    fi

    name=kiln-linux-x64
    temp=$(mktemp -d)
    trap 'rm -rf "$temp"' EXIT
    trap 'exit 1' HUP INT TERM
    printf 'Downloading Kiln %s\n' "${version:-(latest release)}"
    download "$url/$name.tar.gz" "$temp/$name.tar.gz"
    download "$url/SHA256SUMS" "$temp/SHA256SUMS"

    expected=$(awk -v f="$name.tar.gz" '$2 == f { print $1 }' "$temp/SHA256SUMS")
    actual=$(sha256sum "$temp/$name.tar.gz" | awk '{ print $1 }')
    [ -n "$expected" ] || fail 'the release has no checksum for this file; nothing was installed.'
    [ "$expected" = "$actual" ] || fail 'the download does not match its checksum; nothing was installed.'

    tar -xzf "$temp/$name.tar.gz" -C "$temp"
    # Run before it replaces anything: this is what fails on a system it does not support.
    installed=$("$temp/$name/kiln" --version) ||
        fail 'the program does not run here; nothing was installed. It needs glibc 2.35 or newer, ICU (libicu) and OpenSSL.'

    mkdir -p "$dir"
    # A copy next to it, then a rename: a Kiln that is running keeps its file, and there is never half of one.
    cp "$temp/$name/kiln" "$dir/.kiln.new"
    chmod 755 "$dir/.kiln.new"
    mv -f "$dir/.kiln.new" "$dir/kiln"
    printf 'Installed %s to %s\n' "$installed" "$dir/kiln"

    # shellcheck disable=SC2016 # $PATH is for the user's shell to expand, not this one.
    case :$PATH: in
        *":$dir:"*) printf 'Start it with: kiln -S yourserver\n' ;;
        *) printf '%s is not on your PATH. Add this to your shell profile (~/.bashrc, ~/.zshrc):\n\n    export PATH="%s:$PATH"\n' "$dir" "$dir" ;;
    esac
}

main "$@"
