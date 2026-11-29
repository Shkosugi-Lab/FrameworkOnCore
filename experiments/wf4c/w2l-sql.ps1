# The local SQL Server container of the Linux checks (w2l-sql on the docker network w2l), started once and shared:
# run-linux.ps1, run-linux-site.ps1 and the tests' run-tests-linux.ps1 dot-source this file.
#
#   . (Join-Path $PSScriptRoot 'w2l-sql.ps1')        # (from tests\FrameworkOnCore.Tests: ..\..\experiments\wf4c\w2l-sql.ps1)
#   Start-W2lSql                                      # running, answering; $W2lSqlPassword is its sa password
#
# The three had their own copy, and one of them published the port (127.0.0.1:14333, for the operations suite's state
# checks) where the two others did not: a run of the tests' script and then run-linux.ps1 removed the container to start it
# with the port, and the databases another script had made (dnn_linux, imis_linux) were lost. Now it is always published.

$W2lSqlPassword = 'W2l_local_Passw0rd'   # a throwaway local container

function Start-W2lSql {
    docker network create w2l 2>$null | Out-Null
    if ((docker inspect -f '{{.State.Running}}' w2l-sql 2>$null) -ne 'true' -or -not (docker port w2l-sql 1433 2>$null)) {
        docker rm -f w2l-sql 2>$null | Out-Null
        docker run -d --name w2l-sql --network w2l -p 127.0.0.1:14333:1433 -e ACCEPT_EULA=Y -e "MSSQL_SA_PASSWORD=$W2lSqlPassword" mcr.microsoft.com/mssql/server:2022-latest | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'could not start SQL Server' }
    }
    foreach ($attempt in 1..60) {
        docker exec w2l-sql /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P $W2lSqlPassword -C -Q 'SELECT 1' 2>$null | Out-Null
        if ($LASTEXITCODE -eq 0) { return }
        Start-Sleep -Seconds 2
    }
    throw 'SQL Server (w2l-sql) does not answer'
}
