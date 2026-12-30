#!/usr/bin/env bash
# Installer for the nebra CLI on Linux and macOS.
#
# Detects the host OS + architecture, downloads the matching release archive
# from https://github.com/nebra-lang/nebra/releases/latest, puts the binary into
# ~/.nebra, and links it into ~/.local/bin as `nebra` and `neb` so both work in
# any new shell. Only `nebra` is replaced in an existing directory, everything
# else in it stays. Honour these env vars to override:
#   NEBRA_INSTALL_DIR  - where to put the binary           (default ~/.nebra)
#   NEBRA_BIN_DIR      - where the `nebra` and `neb` links go (default ~/.local/bin)
#   NEBRA_VERSION      - install a specific tag            (default: latest)
#
# Usage: curl -fsSL https://raw.githubusercontent.com/nebra-lang/nebra/master/scripts/install.sh | bash
#        curl -fsSL https://raw.githubusercontent.com/nebra-lang/nebra/master/scripts/install.sh | NEBRA_VERSION=v0.5.0 bash

set -euo pipefail

REPO="nebra-lang/nebra"
BUILD_GUIDE="https://nebra-lang.github.io/docs/getting-started/installation#building-from-source"
INSTALL_DIR="${NEBRA_INSTALL_DIR:-$HOME/.nebra}"
BIN_DIR="${NEBRA_BIN_DIR:-$HOME/.local/bin}"
TAG="${NEBRA_VERSION:-latest}"
TEMPORARY=""
UNFINISHED=""

say() {
    if [ -t 1 ] && [ -z "${NO_COLOR:-}" ]; then
        printf '\033[%sm%s\033[0m %s\n' "$1" "$2" "$3"
    else
        printf '%s %s\n' "$2" "$3"
    fi
}

err() { say 31 "error:" "$*" >&2; exit 1; }
info() { say 36 "==>" "$*"; }

clean_up() {
    [ -z "$TEMPORARY" ] || rm -rf "$TEMPORARY"
    [ -z "$UNFINISHED" ] || rm -f "$UNFINISHED"
}

find_platform() {
    local system processor
    case "$(uname -s)" in
        Linux)  system="linux" ;;
        Darwin) system="osx" ;;
        *) err "Unsupported OS: $(uname -s) (only Linux and macOS are supported by this script)." ;;
    esac

    case "$(uname -m)" in
        x86_64|amd64)  processor="x64" ;;
        aarch64|arm64) processor="arm64" ;;
        *) err "Unsupported architecture: $(uname -m)." ;;
    esac

    if [ "$system-$processor" = "osx-x64" ]; then
        [ "$(sysctl -n hw.optional.arm64 2>/dev/null || true)" = "1" ] \
            || err "There is no prebuilt nebra for Macs with an Intel processor. Build it from its sources: $BUILD_GUIDE"
        processor="arm64"
    fi

    printf '%s' "$system-$processor"
}

find_newest_tag() {
    local answer pattern='"tag_name":[[:space:]]*"([^"]+)"'
    answer="$(curl -fsSL "https://api.github.com/repos/${REPO}/releases/latest")" \
        || err "Could not ask GitHub for the latest release."
    [[ "$answer" =~ $pattern ]] || err "Could not determine latest release tag."
    printf '%s' "${BASH_REMATCH[1]}"
}

verify() {
    local archive="$1" url="$2" status
    status="$(curl -sSL -o "$TEMPORARY/$archive.sha256" -w '%{http_code}' "$url.sha256")" \
        || err "Could not download the checksum: $url.sha256"
    case "$status" in
        200) ;;
        404) info "The release has no checksum for $archive, so the download is not verified."; return ;;
        *) err "Could not download the checksum: $url.sha256 (HTTP $status)" ;;
    esac

    info "Verifying checksum..."
    local mismatch="The checksum of $archive does not match the one of the release. Nothing was installed."
    if command -v sha256sum >/dev/null; then
        (cd "$TEMPORARY" && sha256sum -c "$archive.sha256" >/dev/null 2>&1) || err "$mismatch"
    elif command -v shasum >/dev/null; then
        (cd "$TEMPORARY" && shasum -a 256 -c "$archive.sha256" >/dev/null 2>&1) || err "$mismatch"
    else
        info "Neither sha256sum nor shasum was found, so the download is not verified."
    fi
}

place() {
    local content="$1" document
    mkdir -p "$INSTALL_DIR" || err "Could not create $INSTALL_DIR."
    INSTALL_DIR="$(cd "$INSTALL_DIR" >/dev/null && pwd)"
    [ ! -d "$INSTALL_DIR/nebra" ] || err "$INSTALL_DIR/nebra is a directory. Choose another NEBRA_INSTALL_DIR."

    UNFINISHED="$INSTALL_DIR/.nebra-$$"
    cp "$content/nebra" "$UNFINISHED" && chmod 755 "$UNFINISHED" && mv -f "$UNFINISHED" "$INSTALL_DIR/nebra" \
        || err "Could not write $INSTALL_DIR/nebra."

    for document in LICENSE README.md; do
        if [ -f "$content/$document" ] && [ ! -e "$INSTALL_DIR/$document" ]; then
            cp "$content/$document" "$INSTALL_DIR/$document"
        fi
    done
}

link() {
    local link="$BIN_DIR/$1"
    if [ "$link" -ef "$INSTALL_DIR/nebra" ]; then return; fi
    if [ -d "$link" ] && [ ! -L "$link" ]; then err "$link is a directory. Choose another NEBRA_BIN_DIR."; fi
    ln -sfn "$INSTALL_DIR/nebra" "$link" || err "Could not create the link $link."
}

belongs_to_another_program() {
    [ -e "$1" ] || [ -L "$1" ] || return 1
    case "$(readlink "$1" || true)" in
        */nebra) return 1 ;;
        *) return 0 ;;
    esac
}

add_to_path() {
    local rc=""
    case ":${PATH}:" in *":${BIN_DIR}:"*) return ;; esac
    case "$(basename "${SHELL:-bash}")" in
        bash) rc="$HOME/.bashrc" ;;
        zsh)  rc="${ZDOTDIR:-$HOME}/.zshrc" ;;
    esac

    if [ -z "$rc" ]; then
        info "Add $BIN_DIR to your PATH manually for your shell."
    elif ! grep -qsF "$BIN_DIR" "$rc"; then
        printf '\n# Added by nebra installer\nexport PATH="$PATH:%s"\n' "$BIN_DIR" >> "$rc"
        info "Added $BIN_DIR to PATH via $rc - restart your shell or run: source $rc"
    fi
}

main() {
    local platform archive url hint=""
    command -v curl >/dev/null || err "curl is required."
    command -v tar  >/dev/null || err "tar is required."

    platform="$(find_platform)"
    archive="nebra-$platform.tar.gz"
    if [ "$TAG" = "latest" ]; then
        info "Resolving latest release tag..."
        TAG="$(find_newest_tag)"
    fi

    trap clean_up EXIT
    TEMPORARY="$(mktemp -d)"
    url="https://github.com/${REPO}/releases/download/${TAG}/${archive}"
    info "Downloading ${archive} (${TAG})..."
    case "$platform" in
        osx-*) hint=" The archive for macOS can follow later than the release. Try again in a while, or set NEBRA_VERSION to an earlier release." ;;
    esac
    curl -fSL --progress-bar -o "$TEMPORARY/$archive" "$url" || err "Download failed: $url$hint"
    verify "$archive" "$url"

    mkdir "$TEMPORARY/content"
    tar -xzf "$TEMPORARY/$archive" -C "$TEMPORARY/content" || err "Could not extract $archive. Nothing was installed."
    [ -f "$TEMPORARY/content/nebra" ] || err "$archive does not contain nebra. Nothing was installed."

    info "Installing to ${INSTALL_DIR}..."
    place "$TEMPORARY/content"

    mkdir -p "$BIN_DIR" || err "Could not create $BIN_DIR."
    BIN_DIR="$(cd "$BIN_DIR" >/dev/null && pwd)"
    info "Linking ${BIN_DIR}/nebra and ${BIN_DIR}/neb -> ${INSTALL_DIR}/nebra"
    link nebra
    if belongs_to_another_program "$BIN_DIR/neb"; then
        info "$BIN_DIR/neb belongs to another program and stays as it is. Use nebra in place of neb."
    else
        link neb
    fi
    add_to_path

    echo
    info "nebra ${TAG} installed."
    info "Try: nebra version"
}

main "$@"
