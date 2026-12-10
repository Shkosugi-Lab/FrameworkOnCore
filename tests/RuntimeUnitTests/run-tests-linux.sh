# Runs the runtime's unit tests on Linux, in the .NET SDK's container: started by tests/RuntimeUnitTests/run-tests-linux.ps1,
# which puts the sources in /w as the CI checks them out (git archive of the tracked files, LF line ends), the gitignored
# build tasks beside them, runs the container --privileged and asks for the inotify limit of GitHub's runners.
# FILTER: those tests only (dotnet test --filter), each failure written out. System.Web is built from the sources here.
# MATRIX: runs under those cultures and time zones instead, one after another ("culture@zone" separated by spaces:
# "tr-TR@Asia/Tokyo invariant@UTC": tests/Shared/TestEnvironment.cs's FOC_TEST_CULTURE, and TZ), each one's results
# written to /results/linux-RuntimeUnitTests-<culture>-<zone>.trx (-e MATRIX -v "<folder>:/results"): tests/run-matrix.ps1.
# CASEFS=0: the tests without casefs (by default they run under it, as the converted application's container runs them:
# tests/RuntimeUnitTests/casefs.sh). FOC_CASE_LOG=1: casefs writes each name it found under another case.
# INOTIFY_INSTANCES: fs.inotify.max_user_instances for the run (the container must be --privileged); the previous value
# is set back at the end.
# Exit code: 0 when the build and the tests passed; otherwise the failed build's or dotnet test's (the matrix: 1 when any
# of its runs failed, after all of them ran); 2 when the container was not prepared as run-tests-linux.ps1 prepares it.
set -e
if [ ! -f /w/tests/RuntimeUnitTests/RuntimeUnitTests.csproj ]; then
  echo "no sources in /w: run tests/RuntimeUnitTests/run-tests-linux.ps1"; exit 2
fi
# GitHub's Ubuntu runners allow 128 inotify instances per user (fs.inotify.max_user_instances); Docker Desktop's WSL
# kernel many more, so a bug that took an instance per watched folder passed here and failed in the CI (134a7076). The
# setting is the Docker VM's kernel's, global, not the container's: it applies to every container and to the VM's own
# root processes (dockerd's instances count against the same limit, as the runner's own processes' do there). It is set
# back when this script ends; a container killed before that leaves it set until Docker Desktop restarts or
# `wsl --shutdown` (which resets it).
if [ -n "$INOTIFY_INSTANCES" ]; then
  inotify_previous=$(cat /proc/sys/fs/inotify/max_user_instances)
  if ! echo "$INOTIFY_INSTANCES" > /proc/sys/fs/inotify/max_user_instances 2>/dev/null; then
    echo "fs.inotify.max_user_instances could not be set (the container is not --privileged)"; exit 2
  fi
  trap 'echo "$inotify_previous" > /proc/sys/fs/inotify/max_user_instances' EXIT
  echo "fs.inotify.max_user_instances: $INOTIFY_INSTANCES (was $inotify_previous)"
fi
apt-get update -qq >/dev/null 2>&1 && apt-get install -y -qq --no-install-recommends libgdiplus fonts-liberation2 tzdata >/dev/null 2>&1
# The runtime's NuGet.config names its local feed.
mkdir -p /w/FrameworkOnCore.Runtime/nupkg
cd /w
if [ "${CASEFS:-1}" != 0 ]; then
  # Built by run-tests-linux.ps1 in casefs' build image (CASEFS_LIBRARY: another build).
  source tests/RuntimeUnitTests/casefs.sh /w "${CASEFS_LIBRARY:-/source/libfoccase.so}"
else
  echo "casefs: off (CASEFS=0)"
  with_casefs() { "$@"; }
fi
# Built as the CI builds it (its projects side by side). Web.Extensions compiled against .NET's System.Web facade at times
# (CS7069 IHttpHandlerFactory): the projects' removal of the facade matched Windows paths only (fixed: by its reference's
# metadata).
# From here each command's own status is taken (PIPESTATUS), not its output filter's (grep finding nothing: 1).
set +e
dotnet build tests/RuntimeUnitTests/RuntimeUnitTests.csproj -nologo -v q 2>&1 | grep -E " error "
status=${PIPESTATUS[0]}
if [ "$status" -ne 0 ]; then echo "RuntimeUnitTests: the build failed (exit $status)"; exit "$status"; fi
if [ -z "$MATRIX" ]; then
  # awk, not head: it reads to the end (head's early exit would end dotnet test by SIGPIPE).
  with_casefs dotnet test tests/RuntimeUnitTests/RuntimeUnitTests.csproj --no-build -nologo ${FILTER:+--filter "$FILTER"} \
    --logger "console;verbosity=normal" 2>&1 | grep -vE "^\s+at |^\s*$|Passed |Skipped " | awk 'NR <= 2000'
  exit "${PIPESTATUS[0]}"
fi
failed=0
for entry in $MATRIX; do
  culture=${entry%@*}; zone=${entry#*@}
  echo "== RuntimeUnitTests culture=$culture TZ=${zone:-(none)}"
  # FOC_TEST_TZ as well: the run fails at once if TZ was not taken (an unknown zone).
  FOC_TEST_CULTURE=$culture TZ=$zone FOC_TEST_TZ=$zone with_casefs dotnet test tests/RuntimeUnitTests/RuntimeUnitTests.csproj --no-build -nologo \
    ${FILTER:+--filter "$FILTER"} --logger "trx;LogFileName=/results/linux-RuntimeUnitTests-$culture-${zone//\//_}.trx" 2>&1 \
    | grep -E "^\s+Failed |Passed!|Failed!| error " | awk 'NR <= 300'
  if [ "${PIPESTATUS[0]}" -ne 0 ]; then failed=1; fi
done
exit $failed
