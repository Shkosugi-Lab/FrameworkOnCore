# casefs for the runtime's unit tests on Linux: the converted application's container preloads libfoccase.so
# (experiments/wf4c/casefs: file names without regard to case, as on Windows; the converter's start.sh, DeployWriter.cs),
# so the tests run the runtime the same way. A P/Invoke that goes past the library (a DllImport of "libc" binds to libc's
# own symbol, not the preloaded one) finds no folder written in another case there; without the library in the tests
# such a bug passed them and failed in the containers (SharedInotify's inotify_add_watch, b24a3c0d).
#   source tests/RuntimeUnitTests/casefs.sh <repository> <libfoccase.so> [<more roots, ':' between them>]
#   with_casefs dotnet test ... --no-build
# Sourced by tests/RuntimeUnitTests/run-tests-linux.sh (local, Docker) and by the CI's Linux job
# (.github/workflows/frameworkoncore-packages.yml). The library is built as the deployed one is, by casefs/build.sh in
# its build image (casefs/Dockerfile.build: Ubuntu 20.04, glibc 2.31; foccase.c needs glibc headers older than 2.33, so
# the .NET SDK image's gcc cannot build it): run-tests-linux.ps1 builds it in a container of that image first, the CI in
# a job of its own. This checks that it loads and finds a name written in another case, and defines with_casefs, which
# runs a command with the variables start.sh exports:
#   LD_PRELOAD                   the library
#   FOC_CASE_ROOTS               the folders it applies to: start.sh's is the site (/app); the tests' sites are written
#                                under the temporary folder and read from the repository (the tests' bin), so both
#   WEBFORMSFORCORE_PATH_CASING  0: the runtime's own matching of case off, as start.sh turns it off when the library loads
# FOC_CASE_LOG=1 in the environment is passed on (each name found under another case, on the standard error).
# The build is not preloaded (only what with_casefs runs): MSBuild and the compilers are not what is tested.
casefs_repository=$(cd "${1:?the repository}" && pwd)
casefs_library="${2:?libfoccase.so}"
casefs_roots="$casefs_repository:${TMPDIR:-/tmp}${3:+:$3}"
[ -f "$casefs_library" ] || { echo "casefs: no $casefs_library"; exit 1; }
# start.sh's check that it loads (nothing on the standard error), then that it does what it is for: a file written in
# lower case read in upper case under a root.
if [ -n "$(LD_PRELOAD="$casefs_library" /bin/true 2>&1)" ]; then echo "casefs: libfoccase.so does not load"; exit 1; fi
casefs_check=$(mktemp -d)
echo ok > "$casefs_check/name.txt"
if [ "$(LD_PRELOAD="$casefs_library" FOC_CASE_ROOTS="$casefs_check" cat "$casefs_check/NAME.TXT" 2>/dev/null)" != ok ]; then
  echo "casefs: libfoccase.so does not find names in another case"; exit 1
fi
rm -rf "$casefs_check"
echo "casefs: LD_PRELOAD=$casefs_library FOC_CASE_ROOTS=$casefs_roots WEBFORMSFORCORE_PATH_CASING=0"
with_casefs() {
  LD_PRELOAD="$casefs_library${LD_PRELOAD:+:$LD_PRELOAD}" FOC_CASE_ROOTS="$casefs_roots" WEBFORMSFORCORE_PATH_CASING=0 "$@"
}
