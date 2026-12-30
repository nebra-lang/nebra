#!/usr/bin/env fish
# Installer for the nebra CLI on systems running fish (e.g. CachyOS).
#
# Detects the host OS + architecture, downloads the matching release archive
# from https://github.com/nebra-lang/nebra/releases/latest, puts the binary into
# ~/.nebra, links it into ~/.local/bin as `nebra` and `neb`, and persists
# ~/.local/bin on $fish_user_paths so both work in any new fish session. Only
# `nebra` is replaced in an existing directory, everything else in it stays.
# Honour:
#   NEBRA_INSTALL_DIR  - where to put the binary           (default ~/.nebra)
#   NEBRA_BIN_DIR      - where the `nebra` and `neb` links go (default ~/.local/bin)
#   NEBRA_VERSION      - install a specific tag            (default: latest)
#
# Usage: curl -fsSL https://raw.githubusercontent.com/nebra-lang/nebra/master/scripts/install.fish | fish
#        curl -fsSL https://raw.githubusercontent.com/nebra-lang/nebra/master/scripts/install.fish | NEBRA_VERSION=v0.5.0 fish

set -g repo "nebra-lang/nebra"
set -g build_guide "https://nebra-lang.github.io/docs/getting-started/installation#building-from-source"
set -g install_dir (test -n "$NEBRA_INSTALL_DIR"; and echo $NEBRA_INSTALL_DIR; or echo "$HOME/.nebra")
set -g bin_dir     (test -n "$NEBRA_BIN_DIR";     and echo $NEBRA_BIN_DIR;     or echo "$HOME/.local/bin")
set -g tag         (test -n "$NEBRA_VERSION";     and echo $NEBRA_VERSION;     or echo "latest")
set -g temporary
set -g unfinished

function _nebra_say -a color label text
    if isatty stdout; and test -z "$NO_COLOR"
        set_color $color
        printf '%s ' $label
        set_color normal
    else
        printf '%s ' $label
    end
    printf '%s\n' $text
end

function _nebra_err
    _nebra_say red "error:" "$argv" >&2
    exit 1
end

function _nebra_info
    _nebra_say cyan "==>" "$argv"
end

function _nebra_cleanup --on-event fish_exit
    test -n "$temporary"; and rm -rf $temporary
    test -n "$unfinished"; and rm -f $unfinished
end

function _nebra_find_platform
    set -l system_name (uname -s)
    switch $system_name
        case Linux
            set -g os_tag "linux"
        case Darwin
            set -g os_tag "osx"
        case '*'
            _nebra_err "Unsupported OS: $system_name (only Linux and macOS are supported by this script)."
    end

    set -l processor (uname -m)
    switch $processor
        case x86_64 amd64
            set -g arch_tag "x64"
        case aarch64 arm64
            set -g arch_tag "arm64"
        case '*'
            _nebra_err "Unsupported architecture: $processor."
    end

    if test "$os_tag-$arch_tag" = "osx-x64"
        set -l is_apple_silicon (sysctl -n hw.optional.arm64 2>/dev/null)
        test "$is_apple_silicon" = "1"
        or _nebra_err "There is no prebuilt nebra for Macs with an Intel processor. Build it from its sources: $build_guide"
        set -g arch_tag "arm64"
    end
end

function _nebra_find_newest_tag
    set -l answer (curl -fsSL "https://api.github.com/repos/$repo/releases/latest")
    or _nebra_err "Could not ask GitHub for the latest release."
    set -g tag (string match -rg '"tag_name":\s*"([^"]+)"' -- $answer)[1]
    test -n "$tag"; or _nebra_err "Could not determine latest release tag."
end

function _nebra_verify -a archive url
    set -l http_status (curl -sSL -o "$temporary/$archive.sha256" -w '%{http_code}' "$url.sha256")
    or _nebra_err "Could not download the checksum: $url.sha256"
    switch $http_status
        case 200
        case 404
            _nebra_info "The release has no checksum for $archive, so the download is not verified."
            return
        case '*'
            _nebra_err "Could not download the checksum: $url.sha256 (HTTP $http_status)"
    end

    _nebra_info "Verifying checksum..."
    set -l checker
    if command -q sha256sum
        set checker sha256sum
    else if command -q shasum
        set checker shasum -a 256
    else
        _nebra_info "Neither sha256sum nor shasum was found, so the download is not verified."
        return
    end

    pushd $temporary >/dev/null
    $checker -c "$archive.sha256" >/dev/null 2>&1
    or _nebra_err "The checksum of $archive does not match the one of the release. Nothing was installed."
    popd >/dev/null
end

function _nebra_place -a content
    mkdir -p $install_dir
    and set -g install_dir (builtin realpath -s $install_dir)
    or _nebra_err "Could not create $install_dir."
    test -d "$install_dir/nebra"
    and _nebra_err "$install_dir/nebra is a directory. Choose another NEBRA_INSTALL_DIR."

    set -g unfinished "$install_dir/.nebra-$fish_pid"
    cp "$content/nebra" $unfinished
    and chmod 755 $unfinished
    and mv -f $unfinished "$install_dir/nebra"
    or _nebra_err "Could not write $install_dir/nebra."

    for document in LICENSE README.md
        if test -f "$content/$document"; and not test -e "$install_dir/$document"
            cp "$content/$document" "$install_dir/$document"
            or _nebra_err "Could not write $install_dir/$document."
        end
    end
end

function _nebra_link -a name
    set -l link "$bin_dir/$name"
    set -l current (builtin realpath $link 2>/dev/null)
    set -l binary (builtin realpath "$install_dir/nebra")
    if test "$current" = "$binary"
        return
    end
    if test -d $link; and not test -L $link
        _nebra_err "$link is a directory. Choose another NEBRA_BIN_DIR."
    end
    ln -sfn "$install_dir/nebra" $link
    or _nebra_err "Could not create the link $link."
end

function _nebra_belongs_to_another_program -a path
    if not test -e $path; and not test -L $path
        return 1
    end
    not string match -q '*/nebra' -- (readlink $path)
end

function _nebra_main
    command -q curl; or _nebra_err "curl is required."
    command -q tar;  or _nebra_err "tar is required."

    _nebra_find_platform
    set -l archive "nebra-$os_tag-$arch_tag.tar.gz"
    if test "$tag" = "latest"
        _nebra_info "Resolving latest release tag..."
        _nebra_find_newest_tag
    end

    set -g temporary (mktemp -d)
    or _nebra_err "Could not create a temporary directory."
    set -l url "https://github.com/$repo/releases/download/$tag/$archive"
    set -l hint ""
    if test "$os_tag" = "osx"
        set hint " The archive for macOS can follow later than the release. Try again in a while, or set NEBRA_VERSION to an earlier release."
    end
    _nebra_info "Downloading $archive ($tag)..."
    curl -fSL --progress-bar -o "$temporary/$archive" $url
    or _nebra_err "Download failed: $url$hint"
    _nebra_verify $archive $url

    mkdir "$temporary/content"
    and tar -xzf "$temporary/$archive" -C "$temporary/content"
    or _nebra_err "Could not extract $archive. Nothing was installed."
    test -f "$temporary/content/nebra"
    or _nebra_err "$archive does not contain nebra. Nothing was installed."

    _nebra_info "Installing to $install_dir..."
    _nebra_place "$temporary/content"

    mkdir -p $bin_dir
    and set -g bin_dir (builtin realpath -s $bin_dir)
    or _nebra_err "Could not create $bin_dir."
    _nebra_info "Linking $bin_dir/nebra and $bin_dir/neb -> $install_dir/nebra"
    _nebra_link nebra
    if _nebra_belongs_to_another_program "$bin_dir/neb"
        _nebra_info "$bin_dir/neb belongs to another program and stays as it is. Use nebra in place of neb."
    else
        _nebra_link neb
    end

    if not contains $bin_dir $fish_user_paths
        set -U fish_user_paths $bin_dir $fish_user_paths
        or _nebra_err "Could not add $bin_dir to fish_user_paths."
        _nebra_info "Added $bin_dir to fish_user_paths."
    end

    echo
    _nebra_info "nebra $tag installed."
    _nebra_info "Try: nebra version"
end

_nebra_main
