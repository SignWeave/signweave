#!/bin/sh
# Blazor-WASM-on-.NET-10 launch sequence for Playwright.
# dotnet's implicit restore omits the browser-wasm RID and trips NETSDK1047,
# so we run restore + build + run as three explicit phases.
#
# The restore/build phases are wrapped in a small bounded retry: the
# `--runtime browser-wasm --force` restore fetches the WASM runtime pack fresh
# and is prone to transient CI failures (network / workload-version drift on the
# hosted runner image / resource pressure). A genuine, persistent error STILL
# fails after the retries are exhausted -- only transients are absorbed, real
# build breaks are never masked. Combined phase output is appended to a log file
# and, on final failure, echoed to stdout so the offending phase is diagnosable
# (Playwright otherwise suppresses webServer output; the workflow also uploads
# this log as an artifact on failure).

set -e

# Single source for the retry defaults, referenced by both the env defaulting and the coercion below.
DEFAULT_MAX_ATTEMPTS=3
DEFAULT_BACKOFF_SECS=3
LOG_FILE="${BLAZOR_E2E_LOG:-start-blazor.log}"
MAX_ATTEMPTS="${BLAZOR_E2E_MAX_ATTEMPTS:-$DEFAULT_MAX_ATTEMPTS}"
BACKOFF_SECS="${BLAZOR_E2E_BACKOFF_SECS:-$DEFAULT_BACKOFF_SECS}"
# These are env-overridable; coerce a non-numeric or non-positive MAX_ATTEMPTS (which would skip the
# retry loop entirely -> a false success where nothing is built) and a non-numeric BACKOFF_SECS
# (which would break `sleep` and trip dash arithmetic with "Illegal number") back to safe defaults.
case "$MAX_ATTEMPTS" in ''|*[!0-9]*) MAX_ATTEMPTS=$DEFAULT_MAX_ATTEMPTS ;; esac
if [ "$MAX_ATTEMPTS" -lt 1 ]; then MAX_ATTEMPTS=$DEFAULT_MAX_ATTEMPTS; fi
case "$BACKOFF_SECS" in ''|*[!0-9]*) BACKOFF_SECS=$DEFAULT_BACKOFF_SECS ;; esac
: >"$LOG_FILE"

log() {
    printf '[start-blazor] %s\n' "$1" | tee -a "$LOG_FILE"
}

# run_with_retry LABEL CMD [ARGS...]
# Runs CMD up to MAX_ATTEMPTS times with a linear backoff, appending its combined
# output to LOG_FILE. Returns the command's real exit status on persistent
# failure so the caller's `|| exit` still fails the launch. errexit stays safe
# NOT because of the caller's `|| exit`, but because each attempt runs as the left
# side of `... && return 0` below: POSIX exempts any non-final command of an AND-OR
# list from `set -e`, so a failed attempt does not abort -- execution falls through
# to capture `$?` and decide whether to retry (portable across bash and dash).
run_with_retry() {
    label=$1
    shift
    attempt=1
    while [ "$attempt" -le "$MAX_ATTEMPTS" ]; do
        log "$label: attempt $attempt/$MAX_ATTEMPTS"
        # `cmd && return 0` keeps a failure out of any inherited errexit (the
        # command's status is tested), so on failure we fall through and read
        # the real exit code instead of aborting.
        "$@" >>"$LOG_FILE" 2>&1 && return 0
        rc=$?
        if [ "$attempt" -ge "$MAX_ATTEMPTS" ]; then
            log "$label: FAILED after $MAX_ATTEMPTS attempts (exit $rc) -- genuine failure, giving up"
            echo "----- start-blazor: last output of '$label' -----"
            tail -n 200 "$LOG_FILE" 2>/dev/null || cat "$LOG_FILE"
            echo "----- start-blazor: end of $LOG_FILE -----"
            return "$rc"
        fi
        backoff=$((attempt * BACKOFF_SECS))
        log "$label: attempt $attempt failed (exit $rc); retrying in ${backoff}s (assuming transient)"
        sleep "$backoff"
        attempt=$((attempt + 1))
    done
}

# Retry restore+build AS A UNIT: the browser-wasm restore can exit 0 yet leave the
# framework references unresolved for the wasm TFM (observed intermittently as CS0234
# in the build phase). Re-running `build --no-restore` alone cannot recover that --
# only a fresh `--force` restore does -- so each attempt re-restores before rebuilding.
restore_and_build() {
    # `|| return 1` on EACH command keeps both exempt from errexit regardless of whether a
    # function called in an errexit-ignored context propagates that into its body (bash does;
    # POSIX/dash leaves it unspecified). A bare `restore && build` would make `build` the
    # final command of the list -- not exempt -- so under dash a build failure could abort the
    # script instead of returning to run_with_retry. This form always returns to be retried.
    dotnet restore ../SampleBackend.Blazor.csproj --runtime browser-wasm --force --nologo || return 1
    dotnet build ../SampleBackend.Blazor.csproj --no-restore --nologo || return 1
}
run_with_retry "restore+build (browser-wasm)" restore_and_build || exit 1

log "launch: dotnet run --urls http://localhost:5176"
exec dotnet run --project ../SampleBackend.Blazor.csproj --no-build --no-launch-profile --urls http://localhost:5176
