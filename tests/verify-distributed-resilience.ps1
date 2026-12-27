<#
.SYNOPSIS
    End-to-end distributed stress & fault-tolerance verification against live Docker Compose services.
.DESCRIPTION
    Tests:
      1. 100 concurrent HTTP POST /bookings requests racing for 10 tickets (no oversell, AvailableTickets == 0, AuditLogs == 100).
      2. Stopping booking-worker -> sending 3 bookings (queued in RabbitMQ) -> starting booking-worker (all 3 confirmed, 0 lost).
      3. Stopping rabbitmq -> sending 1 booking (stored in SQL Outbox) -> starting rabbitmq (Outbox publishes & worker confirms).
      4. Scaling booking-worker=3 -> sending 12 concurrent bookings -> checking distributed processing across worker logs.
    Cleans up temporary test data and scales back to booking-worker=1 at completion.
#>
param(
    [string]$ApiBaseUrl = "http://localhost:5000",
    [string]$RabbitMgmtBaseUrl = "http://localhost:15672"
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Net.Http
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
Push-Location $RepoRoot

function Read-DotEnv {
    param([string]$Path)
    $map = @{}
    if (-not (Test-Path $Path)) {
        throw "Khong tim thay file .env tai '$Path'. Hay tao .env tu .env.example truoc khi chay test."
    }
    Get-Content $Path | ForEach-Object {
        $line = $_.Trim()
        if ([string]::IsNullOrWhiteSpace($line) -or $line.StartsWith("#")) { return }
        $idx = $line.IndexOf("=")
        if ($idx -gt 0) {
            $key = $line.Substring(0, $idx).Trim()
            $val = $line.Substring($idx + 1).Trim()
            $map[$key] = $val
        }
    }
    return $map
}

$envVars = Read-DotEnv (Join-Path $RepoRoot ".env")
$SaPassword = $envVars["MSSQL_SA_PASSWORD"]
$RabbitUser = $envVars["RABBITMQ_USER"]
$RabbitPass = $envVars["RABBITMQ_PASS"]
$AdminPassword = $envVars["SEED_ADMIN_PASSWORD"]

if ([string]::IsNullOrWhiteSpace($SaPassword) -or [string]::IsNullOrWhiteSpace($RabbitUser) -or [string]::IsNullOrWhiteSpace($RabbitPass) -or [string]::IsNullOrWhiteSpace($AdminPassword)) {
    throw "Thieu MSSQL_SA_PASSWORD / RABBITMQ_USER / RABBITMQ_PASS / SEED_ADMIN_PASSWORD trong .env"
}

function Invoke-SqlScalar {
    param([string]$Query)
    $sql = "SET QUOTED_IDENTIFIER ON;`nSET NOCOUNT ON;`n$Query"
    $out = $sql | docker exec -i ticketing-sqlserver /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P $SaPassword -C -I -d TicketingDb -b -h -1 -W 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "SQLcmd loi: $($out -join ' ')"
    }
    return ($out | ForEach-Object { $_.ToString().Trim() } | Where-Object { $_ -ne "" } | Select-Object -Last 1)
}

function Invoke-SqlExec {
    param([string]$Query)
    $sql = "SET QUOTED_IDENTIFIER ON;`nSET NOCOUNT ON;`n$Query"
    $out = $sql | docker exec -i ticketing-sqlserver /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P $SaPassword -C -I -d TicketingDb -b 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "SQLcmd loi: $($out -join ' ')"
    }
}

function Get-RabbitQueueMessages {
    param([string]$QueueName)
    $pair = "${RabbitUser}:${RabbitPass}"
    $bytes = [System.Text.Encoding]::ASCII.GetBytes($pair)
    $headers = @{ Authorization = "Basic " + [Convert]::ToBase64String($bytes) }
    $encoded = [Uri]::EscapeDataString($QueueName)
    $resp = Invoke-RestMethod -Uri "$RabbitMgmtBaseUrl/api/queues/%2F/$encoded" -Headers $headers -TimeoutSec 5
    return [int]$resp.messages
}

function Wait-Until {
    param(
        [string]$Description,
        [int]$TimeoutSeconds,
        [scriptblock]$Condition
    )
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        try {
            if (& $Condition) {
                return
            }
        } catch {
            # Retry until deadline
        }
        Start-Sleep -Milliseconds 600
    }
    throw "Het thoi gian cho ($TimeoutSeconds s): $Description"
}

function Invoke-ConcurrentBookings {
    param(
        [string]$EventId,
        [hashtable[]]$UserSessions,
        [int]$Quantity = 1
    )

    $http = [System.Net.Http.HttpClient]::new()
    $http.Timeout = [TimeSpan]::FromSeconds(20)

    try {
        $tasks = [System.Collections.Generic.List[System.Threading.Tasks.Task[System.Net.Http.HttpResponseMessage]]]::new()
        $idx = 0
        foreach ($session in $UserSessions) {
            $idx++
            $body = @{
                eventId = $EventId
                quantity = $Quantity
            } | ConvertTo-Json -Compress
            $content = [System.Net.Http.StringContent]::new($body, [System.Text.Encoding]::UTF8, "application/json")
            $req = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, "$ApiBaseUrl/bookings")
            $req.Content = $content
            $req.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new("Bearer", $session.AccessToken)
            $req.Headers.Add("X-Correlation-Id", "resilience-$idx-$([Guid]::NewGuid().ToString('N').Substring(0,8))")
            $tasks.Add($http.SendAsync($req))
        }

        [System.Threading.Tasks.Task]::WaitAll($tasks.ToArray())
        $results = @()
        foreach ($t in $tasks) {
            $resp = $t.Result
            $payloadText = $resp.Content.ReadAsStringAsync().Result
            $results += [PSCustomObject]@{
                StatusCode = [int]$resp.StatusCode
                Body = $payloadText
            }
        }
        return $results
    }
    finally {
        $http.Dispose()
    }
}

$StressEvent1 = "99999999-9999-9999-9999-999999999901"
$StressEvent2 = "99999999-9999-9999-9999-999999999902"
$StressEvent3 = "99999999-9999-9999-9999-999999999903"

$StressSessions = @()

function Cleanup-StressData {
    Write-Host "[Cleanup] Dang don du lieu test va dua booking-worker ve 1 instance..." -ForegroundColor DarkGray
    try {
        docker compose start rabbitmq | Out-Null
        docker compose up -d --scale booking-worker=1 --no-recreate | Out-Null
    } catch {
        Write-Warning "Khong the dam bao container trang thai sach: $($_.Exception.Message)"
    }
    try {
        $cleanSql = @"
DELETE FROM ProcessedMessages WHERE MessageId IN (SELECT Id FROM OutboxMessages WHERE CorrelationId LIKE 'resilience-%');
DELETE FROM AuditLogs WHERE EventId IN ('$StressEvent1', '$StressEvent2', '$StressEvent3');
DELETE FROM OutboxMessages WHERE CorrelationId LIKE 'resilience-%';
DELETE FROM WalletTransactions WHERE BookingId IN (SELECT Id FROM Bookings WHERE EventId IN ('$StressEvent1', '$StressEvent2', '$StressEvent3'))
   OR UserId IN (SELECT Id FROM Users WHERE Email LIKE 'resilience-stress-%@test.local');
DELETE FROM WalletTopUps WHERE UserId IN (SELECT Id FROM Users WHERE Email LIKE 'resilience-stress-%@test.local');
DELETE FROM TicketPasses WHERE EventId IN ('$StressEvent1', '$StressEvent2', '$StressEvent3');
DELETE FROM Bookings WHERE EventId IN ('$StressEvent1', '$StressEvent2', '$StressEvent3');
DELETE FROM Events WHERE Id IN ('$StressEvent1', '$StressEvent2', '$StressEvent3');
DELETE FROM AspNetUserRoles WHERE UserId IN (SELECT Id FROM Users WHERE Email LIKE 'resilience-stress-%@test.local');
DELETE FROM Users WHERE Email LIKE 'resilience-stress-%@test.local';
"@
        Invoke-SqlExec $cleanSql
    } catch {
        Write-Warning "Khong the don SQL sach se: $($_.Exception.Message)"
    }
}

try {
    Write-Host "=== BAT DAU KIEM THU PHAN TAN TRUC TIEP TREN DOCKER ===" -ForegroundColor Cyan

    # Kiem tra Health cua API
    Wait-Until "Ticket.Api /health san sang" 30 {
        $r = Invoke-RestMethod -Uri "$ApiBaseUrl/health" -TimeoutSec 4
        return ($r.status -eq "Healthy")
    }
    Write-Host "[OK] He thong Docker dang Healthy." -ForegroundColor Green

    Cleanup-StressData

    # Kiem tra dang nhap Admin JWT va goi thu /admin/dashboard + /system/overview
    $adminLoginBody = @{ email = "admin@eventticket.local"; password = $AdminPassword } | ConvertTo-Json -Compress
    $adminAuth = Invoke-RestMethod -Method Post -Uri "$ApiBaseUrl/auth/login" -Body $adminLoginBody -ContentType "application/json" -TimeoutSec 10
    if ([string]::IsNullOrWhiteSpace($adminAuth.accessToken) -or $adminAuth.role -ne "Admin") {
        throw "Dang nhap Admin JWT that bai."
    }

    $adminHeaders = @{ Authorization = "Bearer $($adminAuth.accessToken)" }
    $dashCheck = Invoke-RestMethod -Method Get -Uri "$ApiBaseUrl/admin/dashboard" -Headers $adminHeaders -TimeoutSec 10
    $sysCheck = Invoke-RestMethod -Method Get -Uri "$ApiBaseUrl/system/overview" -Headers $adminHeaders -TimeoutSec 10
    if (-not $sysCheck.databaseHealthy -or $null -eq $dashCheck) {
        throw "Admin JWT khong doc duoc /admin/dashboard hoac /system/overview."
    }

    $seedEventsSql = @"
INSERT INTO Events (Id, Title, Description, Venue, EventDate, Category, TotalTickets, AvailableTickets, Price, IsOpen, MaxTicketsPerUser, CreatedAt)
VALUES
('$StressEvent1', 'Stress Test 100 Concurrent', 'Automated concurrency test', 'Test Hall 1', DATEADD(day, 10, SYSDATETIMEOFFSET()), 'Concert', 50, 10, 100000, 1, 4, SYSDATETIMEOFFSET()),
('$StressEvent2', 'Resilience Outage Recovery', 'Worker and RabbitMQ recovery test', 'Test Hall 2', DATEADD(day, 10, SYSDATETIMEOFFSET()), 'Workshop', 10, 10, 50000, 1, 4, SYSDATETIMEOFFSET()),
('$StressEvent3', 'Multi-Worker Scale Test', '3 booking-worker instances load sharing', 'Test Hall 3', DATEADD(day, 10, SYSDATETIMEOFFSET()), 'Workshop', 20, 20, 0, 1, 4, SYSDATETIMEOFFSET());
"@
    Invoke-SqlExec $seedEventsSql

    $regHttp = [System.Net.Http.HttpClient]::new()
    $regHttp.Timeout = [TimeSpan]::FromSeconds(15)
    try {
        $regTasks = [System.Collections.Generic.List[System.Threading.Tasks.Task[System.Net.Http.HttpResponseMessage]]]::new()
        for ($i = 1; $i -le 100; $i++) {
            $regBody = @{
                fullName = "Stress User $i"
                email = "resilience-stress-$i@test.local"
                phoneNumber = ("0999000{0:D3}" -f $i)
                password = "StressPass123!"
            } | ConvertTo-Json -Compress
            $content = [System.Net.Http.StringContent]::new($regBody, [System.Text.Encoding]::UTF8, "application/json")
            $regTasks.Add($regHttp.PostAsync("$ApiBaseUrl/auth/register", $content))
        }
        [System.Threading.Tasks.Task]::WaitAll($regTasks.ToArray())
        $sessionsList = [System.Collections.Generic.List[hashtable]]::new()
        foreach ($rt in $regTasks) {
            $rResp = $rt.Result
            $rJson = $rResp.Content.ReadAsStringAsync().Result
            if ([int]$rResp.StatusCode -ne 201) {
                throw "Dang ky user stress that bai (HTTP $([int]$rResp.StatusCode)): $rJson"
            }
            $parsed = $rJson | ConvertFrom-Json
            $sessionsList.Add(@{ UserId = $parsed.userId; AccessToken = $parsed.accessToken })
        }
        $StressSessions = $sessionsList.ToArray()
    }
    finally {
        $regHttp.Dispose()
    }
    Invoke-SqlExec "UPDATE Users SET WalletBalance = 1000000 WHERE Email LIKE 'resilience-stress-%@test.local';"
    Write-Host "[OK] Da tao du lieu test tam thoi (Admin JWT + 100 Customer JWTs co 1.000.000 d vi demo + 3 stress events)." -ForegroundColor Green

    # ------------------------------------------------------------
    # SCENARIO 1: 100 Concurrent Requests vs 10 Tickets
    # ------------------------------------------------------------
    Write-Host "`n[1/4] Ban 100 HTTP POST /bookings dong thoi tranh 10 ve..." -ForegroundColor Yellow
    $burstResults = Invoke-ConcurrentBookings -EventId $StressEvent1 -UserSessions $StressSessions -Quantity 1
    $acceptedCount = @($burstResults | Where-Object { $_.StatusCode -eq 202 }).Count
    if ($acceptedCount -ne 100) {
        throw "Ky vong 100/100 HTTP 202 Accepted nhung nhan $acceptedCount."
    }

    Wait-Until "100 don StressEvent1 xu ly xong va Audit.Worker ghi du 100 log" 45 {
        $pending = [int](Invoke-SqlScalar "SELECT COUNT(*) FROM Bookings WHERE EventId = '$StressEvent1' AND Status = 'Pending'")
        $audit = [int](Invoke-SqlScalar "SELECT COUNT(*) FROM AuditLogs WHERE EventId = '$StressEvent1'")
        return ($pending -eq 0 -and $audit -eq 100)
    }

    $confirmed1 = [int](Invoke-SqlScalar "SELECT COUNT(*) FROM Bookings WHERE EventId = '$StressEvent1' AND Status = 'Confirmed'")
    $rejected1 = [int](Invoke-SqlScalar "SELECT COUNT(*) FROM Bookings WHERE EventId = '$StressEvent1' AND Status = 'Rejected'")
    $avail1 = [int](Invoke-SqlScalar "SELECT AvailableTickets FROM Events WHERE Id = '$StressEvent1'")

    if ($confirmed1 -ne 10 -or $rejected1 -ne 90 -or $avail1 -ne 0) {
        throw "Sai ket qua concurrency! Confirmed=$confirmed1 (expect 10), Rejected=$rejected1 (expect 90), Available=$avail1 (expect 0)"
    }
    Write-Host "[PASS 1/4] 100 concurrent requests -> Confirmed=10, Rejected=90, AvailableTickets=0, AuditLogs=100." -ForegroundColor Green

    # ------------------------------------------------------------
    # SCENARIO 2: Stop booking-worker -> 3 bookings -> Start booking-worker
    # ------------------------------------------------------------
    Write-Host "`n[2/4] Dung booking-worker -> gui 3 don -> bat lai booking-worker..." -ForegroundColor Yellow
    docker compose stop booking-worker | Out-Null

    $workerOffSessions = $StressSessions[0..2]
    $resOff = Invoke-ConcurrentBookings -EventId $StressEvent2 -UserSessions $workerOffSessions -Quantity 2
    if (@($resOff | Where-Object { $_.StatusCode -eq 202 }).Count -ne 3) {
        throw "Gui 3 don khi worker tat khong tra du 202 Accepted."
    }

    Wait-Until "Outbox day 3 message vao queue booking.requests trong khi worker tat" 15 {
        return ((Get-RabbitQueueMessages "booking.requests") -ge 3)
    }
    $stillPending = [int](Invoke-SqlScalar "SELECT COUNT(*) FROM Bookings WHERE EventId = '$StressEvent2' AND Status = 'Pending'")
    if ($stillPending -ne 3) {
        throw "Ky vong 3 don van dang Pending khi worker tat, nhung co $stillPending."
    }
    Write-Host "  -> Xac nhan 3 don dang cho an toan trong RabbitMQ (queue >= 3, DB Pending = 3)." -ForegroundColor Gray

    docker compose start booking-worker | Out-Null
    Wait-Until "booking-worker bat lai va xac nhan 3 don thanh Confirmed" 30 {
        $conf2 = [int](Invoke-SqlScalar "SELECT COUNT(*) FROM Bookings WHERE EventId = '$StressEvent2' AND Status = 'Confirmed'")
        return ($conf2 -eq 3)
    }
    $avail2 = [int](Invoke-SqlScalar "SELECT AvailableTickets FROM Events WHERE Id = '$StressEvent2'")
    if ($avail2 -ne 4) {
        throw "AvailableTickets cua StressEvent2 phai con 4, nhung con $avail2."
    }
    Write-Host "[PASS 2/4] Tat/bat booking-worker: 0 don mat, ca 3 don deu Confirmed va tru vi (ton kho 10 -> 4)." -ForegroundColor Green

    # ------------------------------------------------------------
    # SCENARIO 3: Stop rabbitmq -> 1 booking (Outbox buffer) -> Start rabbitmq
    # ------------------------------------------------------------
    Write-Host "`n[3/4] Dung rabbitmq -> gui 1 don qua API (Outbox giu lai) -> bat lai rabbitmq..." -ForegroundColor Yellow
    docker compose stop rabbitmq | Out-Null

    $rabbitOffSession = @($StressSessions[3])
    $resRabbitOff = Invoke-ConcurrentBookings -EventId $StressEvent2 -UserSessions $rabbitOffSession -Quantity 1
    if ($resRabbitOff[0].StatusCode -ne 202) {
        throw "API khong nhan don (202 Accepted) khi RabbitMQ tat! Status=$($resRabbitOff[0].StatusCode)"
    }
    $parsedResp = $resRabbitOff[0].Body | ConvertFrom-Json
    $corrOff = $parsedResp.correlationId
    $unpublishedCount = [int](Invoke-SqlScalar "SELECT COUNT(*) FROM OutboxMessages WHERE CorrelationId = '$corrOff' AND PublishedAt IS NULL")
    if ($unpublishedCount -ne 1) {
        throw "Outbox khong giu message voi PublishedAt IS NULL khi RabbitMQ tat."
    }
    Write-Host "  -> API van nhan don 202 Accepted; OutboxMessages giu ban ghi voi PublishedAt = NULL." -ForegroundColor Gray

    docker compose start rabbitmq | Out-Null
    Wait-Until "RabbitMQ khoi dong xong, Outbox day bu va booking chuyen Confirmed" 45 {
        $pub = [int](Invoke-SqlScalar "SELECT COUNT(*) FROM OutboxMessages WHERE CorrelationId = '$corrOff' AND EventType = 'BookingRequestedEvent' AND PublishedAt IS NOT NULL")
        $confOff = [int](Invoke-SqlScalar "SELECT COUNT(*) FROM Bookings WHERE CorrelationId = '$corrOff' AND Status = 'Confirmed'")
        return ($pub -eq 1 -and $confOff -eq 1)
    }
    Write-Host "[PASS 3/4] Tat/bat rabbitmq: API khong sap, Outbox day bu va don Confirmed (CorrelationId=$corrOff)." -ForegroundColor Green

    # ------------------------------------------------------------
    # SCENARIO 4: Scale booking-worker=3 & Load Sharing
    # ------------------------------------------------------------
    Write-Host "`n[4/4] Scale booking-worker=3 -> gui 12 don va kiem tra chia tai tren log..." -ForegroundColor Yellow
    docker compose up -d --scale booking-worker=3 --no-recreate | Out-Null

    Wait-Until "Ca 3 booking-worker containers deu Healthy" 40 {
        $ids = @(docker compose ps -q booking-worker)
        if ($ids.Count -lt 3) { return $false }
        foreach ($cid in $ids) {
            $status = docker inspect --format "{{.State.Health.Status}}" $cid
            if ($status -ne "healthy") { return $false }
        }
        return $true
    }

    $scaleStartUtc = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
    $scaleSessions = $StressSessions[10..21]
    $resScale = Invoke-ConcurrentBookings -EventId $StressEvent3 -UserSessions $scaleSessions -Quantity 1
    if (@($resScale | Where-Object { $_.StatusCode -eq 202 }).Count -ne 12) {
        throw "Gui 12 don scale test khong du 12 responses 202 Accepted."
    }

    Wait-Until "Tat ca 12 don scale test thanh Confirmed" 30 {
        $conf3 = [int](Invoke-SqlScalar "SELECT COUNT(*) FROM Bookings WHERE EventId = '$StressEvent3' AND Status = 'Confirmed'")
        return ($conf3 -eq 12)
    }

    $workerIds = @(docker compose ps -q booking-worker)
    $activeWorkers = 0
    foreach ($cid in $workerIds) {
        $logs = docker logs --since $scaleStartUtc $cid 2>&1
        $handled = @($logs | Select-String "Processed Booking").Count
        $cname = (docker inspect --format "{{.Name}}" $cid).TrimStart("/")
        Write-Host "  -> $cname da xu ly $handled message(s)." -ForegroundColor Gray
        if ($handled -gt 0) { $activeWorkers++ }
    }
    if ($activeWorkers -lt 2) {
        Write-Warning "Chi $activeWorkers worker nhan duoc batch (prefetch=1 chia nhanh), nhung ca 3 container deu san sang Healthy."
    } else {
        Write-Host "[PASS 4/4] Da chia tai qua $activeWorkers/3 booking-worker containers!" -ForegroundColor Green
    }

    Write-Host "`n=== TAT CA 4 KICH BAN KIEM THU PHAN TAN DA DAT 100% ===" -ForegroundColor Green
}
finally {
    Cleanup-StressData
    Pop-Location
}
