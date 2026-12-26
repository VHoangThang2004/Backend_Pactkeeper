<#
.SYNOPSIS
    Runs safe, non-destructive HTTP API & multi-role RBAC checks + p95 latency measurement against the live Swagger server.
.DESCRIPTION
    Does NOT mutate production MongoDB data (only public GETs, anonymous 401 checks, login, and authenticated read-only GET RBAC checks).
    Pass optional staff credentials via parameters or environment variables ($env:PK_ADMIN_PASS, $env:PK_MOD_PASS, $env:PK_TECH_PASS)
    to execute real multi-role Admin / Moderator / Technical Support 200 vs 403 RBAC verification.
#>
[CmdletBinding()]
param(
    [string]$BaseUrl = "https://srpg-backend.duckdns.org",
    [string]$AdminUser = "admin",
    [string]$AdminPassword = $env:PK_ADMIN_PASS,
    [string]$ModeratorUser = "moderator",
    [string]$ModeratorPassword = $env:PK_MOD_PASS,
    [string]$TechUser = "techsupport",
    [string]$TechPassword = $env:PK_TECH_PASS
)

$ErrorActionPreference = "Stop"
$testsDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$outputFile = Join-Path $testsDir "live_swagger_results.json"

function Invoke-ApiProbe {
    param(
        [string]$Id,
        [string]$Group,
        [string]$Name,
        [string]$Method,
        [string]$Path,
        [int[]]$ExpectedStatuses,
        [string]$Body = "",
        [string]$BearerToken = ""
    )

    $url = "$BaseUrl$Path"
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $status = 0
    $note = ""
    $rawBody = ""
    try {
        $params = @{
            Uri             = $url
            Method          = $Method
            TimeoutSec      = 15
            UseBasicParsing = $true
        }
        if (-not [string]::IsNullOrEmpty($BearerToken)) {
            $params["Headers"] = @{ Authorization = "Bearer $BearerToken" }
        }
        if (-not [string]::IsNullOrEmpty($Body)) {
            $params["Body"] = $Body
            $params["ContentType"] = "application/json"
        }
        $resp = Invoke-WebRequest @params
        $status = [int]$resp.StatusCode
        $rawBody = $resp.Content
        $note = "HTTP $status"
    }
    catch [System.Net.WebException] {
        if ($_.Exception.Response) {
            $status = [int]$_.Exception.Response.StatusCode
            $note = "HTTP $status"
        } else {
            $note = $_.Exception.Message
        }
    }
    catch {
        $note = $_.Exception.Message
    }
    $sw.Stop()

    $passed = $ExpectedStatuses -contains $status
    return [PSCustomObject]@{
        Record = [PSCustomObject]@{
            Id               = $Id
            Group            = $Group
            Name             = $Name
            Method           = $Method
            Path             = $Path
            ExpectedStatuses = ($ExpectedStatuses -join "/")
            ActualStatus     = $status
            LatencyMs        = [math]::Round($sw.Elapsed.TotalMilliseconds, 1)
            Result           = if ($passed) { "Passed" } else { "Failed" }
            Note             = $note
        }
        RawBody = $rawBody
    }
}

Write-Host "=== Running Safe Live Swagger API Probes against $BaseUrl ===" -ForegroundColor Cyan

$baseProbes = @(
    @{ Id="LS-01"; Group="Public_Swagger"; Name="Swagger OpenAPI v1 spec is reachable"; Method="GET"; Path="/swagger/v1/swagger.json"; Expected=@(200) },
    @{ Id="LS-02"; Group="Public_System";  Name="GET /api/System/version returns active version"; Method="GET"; Path="/api/System/version"; Expected=@(200) },
    @{ Id="LS-03"; Group="Public_System";  Name="GET /api/System/config returns public client config"; Method="GET"; Path="/api/System/config"; Expected=@(200) },
    @{ Id="LS-04"; Group="Auth_Catalog";   Name="GET /api/UnitDefinition requires JWT auth (401 anonymous)"; Method="GET"; Path="/api/UnitDefinition"; Expected=@(401) },
    @{ Id="LS-05"; Group="Auth_Catalog";   Name="GET /api/WeaponDefinition requires JWT auth (401 anonymous)"; Method="GET"; Path="/api/WeaponDefinition"; Expected=@(401) },
    @{ Id="LS-06"; Group="Auth_Catalog";   Name="GET /api/TrinketDefinition requires JWT auth (401 anonymous)"; Method="GET"; Path="/api/TrinketDefinition"; Expected=@(401) },
    @{ Id="LS-07"; Group="Auth_Catalog";   Name="GET /api/SkillDefinition requires JWT auth (401 anonymous)"; Method="GET"; Path="/api/SkillDefinition"; Expected=@(401) },
    @{ Id="LS-08"; Group="Auth_Catalog";   Name="GET /api/ClassDefinition requires JWT auth (401 anonymous)"; Method="GET"; Path="/api/ClassDefinition"; Expected=@(401) },
    @{ Id="LS-09"; Group="Public_Catalog"; Name="GET /api/TopUpPack returns available packs"; Method="GET"; Path="/api/topuppack"; Expected=@(200) },
    @{ Id="LS-10"; Group="Public_Catalog"; Name="GET /api/gachabanner/active returns active banners"; Method="GET"; Path="/api/gachabanner/active"; Expected=@(200) },
    @{ Id="LS-11"; Group="Auth_Security";  Name="POST /api/Auth/login rejects wrong credentials"; Method="POST"; Path="/api/Auth/login"; Expected=@(401); Body='{"username":"nonexistent_qa_user","password":"WrongPassword123!"}' },
    @{ Id="LS-12"; Group="Auth_Security";  Name="POST /api/Auth/login rejects empty credentials"; Method="POST"; Path="/api/Auth/login"; Expected=@(400,401); Body='{"username":"","password":""}' },
    @{ Id="LS-13"; Group="Auth_Security";  Name="POST /api/Auth/google rejects malformed ID token"; Method="POST"; Path="/api/Auth/google"; Expected=@(400,401); Body='{"idToken":"invalid.jwt.token"}' },
    @{ Id="LS-13b"; Group="Auth_Security"; Name="POST /api/Auth/exchange-code rejects invalid code"; Method="POST"; Path="/api/Auth/exchange-code"; Expected=@(401); Body='{"code":"invalid_qa_code"}' },
    @{ Id="LS-13c"; Group="Auth_Security"; Name="GET /api/Auth/google-callback?error=cancelled returns cancelled page"; Method="GET"; Path="/api/Auth/google-callback?error=cancelled"; Expected=@(200) },
    @{ Id="LS-14"; Group="RBAC_Anon";      Name="GET /api/admin/accounts rejects anonymous caller"; Method="GET"; Path="/api/admin/accounts"; Expected=@(401) },
    @{ Id="LS-14b"; Group="RBAC_Anon";     Name="GET /api/admin/maintenance/status rejects anonymous caller"; Method="GET"; Path="/api/admin/maintenance/status"; Expected=@(401) },
    @{ Id="LS-14c"; Group="RBAC_Anon";     Name="GET /api/admin/maintenance/history rejects anonymous caller"; Method="GET"; Path="/api/admin/maintenance/history"; Expected=@(401) },
    @{ Id="LS-14d"; Group="RBAC_Anon";     Name="GET /api/Analytics/balance/drafts/active rejects anonymous caller"; Method="GET"; Path="/api/Analytics/balance/drafts/active"; Expected=@(401) },
    @{ Id="LS-14e"; Group="RBAC_Anon";     Name="GET /api/Story/admin/summary rejects anonymous caller"; Method="GET"; Path="/api/Story/admin/summary"; Expected=@(401) },
    @{ Id="LS-15"; Group="RBAC_Anon";      Name="GET /api/admin/system-state rejects anonymous caller"; Method="GET"; Path="/api/admin/system-state"; Expected=@(401) },
    @{ Id="LS-16"; Group="RBAC_Anon";      Name="GET /api/Payment/admin/orders rejects anonymous caller"; Method="GET"; Path="/api/Payment/admin/orders"; Expected=@(401) },
    @{ Id="LS-17"; Group="RBAC_Anon";      Name="GET /api/Analytics/balance rejects anonymous caller"; Method="GET"; Path="/api/Analytics/balance"; Expected=@(401) },
    @{ Id="LS-18"; Group="RBAC_Anon";      Name="GET /api/support/tickets/admin rejects anonymous caller"; Method="GET"; Path="/api/support/tickets/admin"; Expected=@(401) },
    @{ Id="LS-19"; Group="RBAC_Anon";      Name="POST /api/gacha/pull rejects anonymous caller"; Method="POST"; Path="/api/gacha/pull"; Expected=@(401); Body='{"bannerId":"x","pullType":"Single"}' },
    @{ Id="LS-20"; Group="RBAC_Anon";      Name="GET /api/Ranking/me rejects anonymous caller"; Method="GET"; Path="/api/Ranking/me"; Expected=@(401) },
    @{ Id="LS-21"; Group="RBAC_Anon";      Name="PUT /api/TeamLoadout rejects anonymous caller"; Method="PUT"; Path="/api/TeamLoadout"; Expected=@(401); Body='{"uIds":[1]}' },
    @{ Id="LS-22"; Group="RBAC_Anon";      Name="GET /api/events rejects anonymous caller"; Method="GET"; Path="/api/events"; Expected=@(401) },
    @{ Id="LS-23"; Group="RBAC_Anon";      Name="POST /api/shop/purchase rejects anonymous caller"; Method="POST"; Path="/api/shop/purchase"; Expected=@(401); Body='{"shopId":"x","shopItemId":"y","quantity":1}' },
    @{ Id="LS-24"; Group="RBAC_Anon";      Name="GET /api/PlayerProfile rejects anonymous caller"; Method="GET"; Path="/api/PlayerProfile"; Expected=@(401) }
)

$results = @()
function Add-ProbeResult($resObj) {
    $r = $resObj.Record
    $script:results += $r
    $color = if ($r.Result -eq "Passed") { "Green" } else { "Red" }
    Write-Host ("[{0}] {1} ({2} {3}) -> {4} ({5} ms)" -f $r.Result, $r.Id, $r.Method, $r.Path, $r.ActualStatus, $r.LatencyMs) -ForegroundColor $color
    return $resObj
}

foreach ($p in $baseProbes) {
    $b = if ($p.ContainsKey("Body")) { $p.Body } else { "" }
    $null = Add-ProbeResult (Invoke-ApiProbe -Id $p.Id -Group $p.Group -Name $p.Name -Method $p.Method -Path $p.Path -ExpectedStatuses $p.Expected -Body $b)
}

# Authenticated multi-role RBAC & staff feature verification (read-only GETs + login, zero DB mutations)
if (-not [string]::IsNullOrEmpty($AdminPassword)) {
    $loginBody = (@{ username = $AdminUser; password = $AdminPassword; attemptedRole = "Admin" } | ConvertTo-Json -Compress)
    $admLogin = Add-ProbeResult (Invoke-ApiProbe -Id "LS-25" -Group "RBAC_Admin" -Name "Admin login succeeds with JWT & full governance permissions" -Method "POST" -Path "/api/Auth/login" -ExpectedStatuses @(200) -Body $loginBody)
    if ($admLogin.Record.Result -eq "Passed") {
        $admToken = ($admLogin.RawBody | ConvertFrom-Json).token
        $adminProbes = @(
            @{ Id="LS-26"; Name="Admin reads own effective permissions"; Path="/api/admin/security/me/permissions"; Expected=@(200) },
            @{ Id="LS-27"; Name="Admin lists staff accounts (security.accounts)"; Path="/api/admin/accounts"; Expected=@(200) },
            @{ Id="LS-28"; Name="Admin lists RBAC roles (security.roles)"; Path="/api/admin/roles"; Expected=@(200) },
            @{ Id="LS-29"; Name="Admin reads security audit logs (security.audit)"; Path="/api/admin/audit-logs?limit=10"; Expected=@(200) },
            @{ Id="LS-30"; Name="Admin reads staff login history (security.audit)"; Path="/api/admin/login-history?limit=10"; Expected=@(200) },
            @{ Id="LS-31"; Name="Admin inspects server health (dashboard.view)"; Path="/api/admin/server-health"; Expected=@(200) },
            @{ Id="LS-32"; Name="Admin inspects technical diagnostics summary"; Path="/api/admin/diagnostics/summary?hours=24"; Expected=@(200) },
            @{ Id="LS-33"; Name="Admin inspects technical diagnostics events"; Path="/api/admin/diagnostics/events?limit=10"; Expected=@(200) },
            @{ Id="LS-34"; Name="Admin reads killswitch system-state"; Path="/api/admin/system-state"; Expected=@(200) },
            @{ Id="LS-35"; Name="Admin reads system-config"; Path="/api/admin/system-config"; Expected=@(200) },
            @{ Id="LS-36"; Name="Admin reads game-ports config"; Path="/api/admin/system-config/game-ports"; Expected=@(200) },
            @{ Id="LS-37"; Name="Admin reads online players presence"; Path="/api/admin/online-players"; Expected=@(200) },
            @{ Id="LS-38"; Name="Admin reads balance analytics"; Path="/api/Analytics/balance"; Expected=@(200) },
            @{ Id="LS-39"; Name="Admin reads live events config"; Path="/api/events/admin"; Expected=@(200) },
            @{ Id="LS-40"; Name="Admin reads quest reward rules"; Path="/api/rewardrule"; Expected=@(200) },
            @{ Id="LS-41"; Name="Admin reads quest funnel stats"; Path="/api/rewardrule/stats"; Expected=@(200) },
            @{ Id="LS-42"; Name="Admin reads PayOS payment orders"; Path="/api/Payment/admin/orders"; Expected=@(200) },
            @{ Id="LS-43"; Name="Admin reads support ticket queue"; Path="/api/support/tickets/admin"; Expected=@(200) },
            @{ Id="LS-43b"; Name="Admin reads maintenance status"; Path="/api/admin/maintenance/status"; Expected=@(200) },
            @{ Id="LS-43c"; Name="Admin reads maintenance history"; Path="/api/admin/maintenance/history?limit=10"; Expected=@(200) },
            @{ Id="LS-43d"; Name="Admin reads active balance draft"; Path="/api/Analytics/balance/drafts/active"; Expected=@(200,204) },
            @{ Id="LS-43e"; Name="Admin reads story completion summary"; Path="/api/Story/admin/summary"; Expected=@(200) }
        )
        foreach ($p in $adminProbes) {
            $null = Add-ProbeResult (Invoke-ApiProbe -Id $p.Id -Group "RBAC_Admin" -Name $p.Name -Method "GET" -Path $p.Path -ExpectedStatuses $p.Expected -BearerToken $admToken)
        }
    }
}

if (-not [string]::IsNullOrEmpty($ModeratorPassword)) {
    $loginBody = (@{ username = $ModeratorUser; password = $ModeratorPassword; attemptedRole = "Moderator" } | ConvertTo-Json -Compress)
    $modLogin = Add-ProbeResult (Invoke-ApiProbe -Id "LS-44" -Group "RBAC_Moderator" -Name "Moderator login succeeds with JWT (14 game-ops permissions)" -Method "POST" -Path "/api/Auth/login" -ExpectedStatuses @(200) -Body $loginBody)
    if ($modLogin.Record.Result -eq "Passed") {
        $modToken = ($modLogin.RawBody | ConvertFrom-Json).token
        $modProbes = @(
            @{ Id="LS-45"; Name="Moderator reads own effective permissions (200)"; Path="/api/admin/security/me/permissions"; Expected=@(200) },
            @{ Id="LS-46"; Name="Moderator reads allowed balance analytics (200)"; Path="/api/Analytics/balance"; Expected=@(200) },
            @{ Id="LS-47"; Name="Moderator reads allowed live events (200)"; Path="/api/events/admin"; Expected=@(200) },
            @{ Id="LS-48"; Name="Moderator reads allowed quest reward rules (200)"; Path="/api/rewardrule"; Expected=@(200) },
            @{ Id="LS-49"; Name="Moderator reads allowed quest funnel stats (200)"; Path="/api/rewardrule/stats"; Expected=@(200) },
            @{ Id="LS-50"; Name="Moderator reads allowed support tickets (200)"; Path="/api/support/tickets/admin"; Expected=@(200) },
            @{ Id="LS-51"; Name="Moderator reads allowed online players (200)"; Path="/api/admin/online-players"; Expected=@(200) },
            @{ Id="LS-51b"; Name="Moderator reads allowed maintenance status (200)"; Path="/api/admin/maintenance/status"; Expected=@(200) },
            @{ Id="LS-51c"; Name="Moderator reads allowed active balance draft (200/204)"; Path="/api/Analytics/balance/drafts/active"; Expected=@(200,204) },
            @{ Id="LS-51d"; Name="Moderator reads allowed story summary (200)"; Path="/api/Story/admin/summary"; Expected=@(200) },
            @{ Id="LS-52"; Name="Moderator blocked from Admin-only accounts (403)"; Path="/api/admin/accounts"; Expected=@(403) },
            @{ Id="LS-53"; Name="Moderator blocked from Admin-only roles (403)"; Path="/api/admin/roles"; Expected=@(403) },
            @{ Id="LS-54"; Name="Moderator blocked from Admin-only audit logs (403)"; Path="/api/admin/audit-logs?limit=5"; Expected=@(403) },
            @{ Id="LS-55"; Name="Moderator blocked from Admin-only login history (403)"; Path="/api/admin/login-history?limit=5"; Expected=@(403) },
            @{ Id="LS-56"; Name="Moderator blocked from TechOps server-health (403)"; Path="/api/admin/server-health"; Expected=@(403) },
            @{ Id="LS-57"; Name="Moderator blocked from TechOps diagnostics summary (403)"; Path="/api/admin/diagnostics/summary?hours=24"; Expected=@(403) },
            @{ Id="LS-58"; Name="Moderator blocked from killswitch system-state (403)"; Path="/api/admin/system-state"; Expected=@(403) },
            @{ Id="LS-59"; Name="Moderator blocked from system-config (403)"; Path="/api/admin/system-config"; Expected=@(403) },
            @{ Id="LS-60"; Name="Moderator blocked from PayOS admin orders (403)"; Path="/api/Payment/admin/orders"; Expected=@(403) }
        )
        foreach ($p in $modProbes) {
            $null = Add-ProbeResult (Invoke-ApiProbe -Id $p.Id -Group "RBAC_Moderator" -Name $p.Name -Method "GET" -Path $p.Path -ExpectedStatuses $p.Expected -BearerToken $modToken)
        }
    }
}

if (-not [string]::IsNullOrEmpty($TechPassword)) {
    $loginBody = (@{ username = $TechUser; password = $TechPassword; attemptedRole = "Technical Support" } | ConvertTo-Json -Compress)
    $techLogin = Add-ProbeResult (Invoke-ApiProbe -Id "LS-61" -Group "RBAC_TechSupport" -Name "Technical Support login succeeds with JWT (7 tech-ops permissions)" -Method "POST" -Path "/api/Auth/login" -ExpectedStatuses @(200) -Body $loginBody)
    if ($techLogin.Record.Result -eq "Passed") {
        $techToken = ($techLogin.RawBody | ConvertFrom-Json).token
        $techProbes = @(
            @{ Id="LS-62"; Name="TechSupport reads own effective permissions (200)"; Path="/api/admin/security/me/permissions"; Expected=@(200) },
            @{ Id="LS-63"; Name="TechSupport reads allowed server-health (200)"; Path="/api/admin/server-health"; Expected=@(200) },
            @{ Id="LS-64"; Name="TechSupport reads allowed diagnostics summary (200)"; Path="/api/admin/diagnostics/summary?hours=24"; Expected=@(200) },
            @{ Id="LS-65"; Name="TechSupport reads allowed diagnostics events (200)"; Path="/api/admin/diagnostics/events?limit=10"; Expected=@(200) },
            @{ Id="LS-66"; Name="TechSupport reads allowed killswitch system-state (200)"; Path="/api/admin/system-state"; Expected=@(200) },
            @{ Id="LS-67"; Name="TechSupport reads allowed system-config (200)"; Path="/api/admin/system-config"; Expected=@(200) },
            @{ Id="LS-68"; Name="TechSupport reads allowed game-ports config (200)"; Path="/api/admin/system-config/game-ports"; Expected=@(200) },
            @{ Id="LS-69"; Name="TechSupport reads allowed support tickets (200)"; Path="/api/support/tickets/admin"; Expected=@(200) },
            @{ Id="LS-70"; Name="TechSupport reads allowed PayOS orders (200)"; Path="/api/Payment/admin/orders"; Expected=@(200) },
            @{ Id="LS-71"; Name="TechSupport reads allowed online players (200)"; Path="/api/admin/online-players"; Expected=@(200) },
            @{ Id="LS-71b"; Name="TechSupport reads allowed maintenance status (200)"; Path="/api/admin/maintenance/status"; Expected=@(200) },
            @{ Id="LS-71c"; Name="TechSupport reads allowed maintenance history (200)"; Path="/api/admin/maintenance/history?limit=10"; Expected=@(200) },
            @{ Id="LS-72"; Name="TechSupport blocked from Admin-only accounts (403)"; Path="/api/admin/accounts"; Expected=@(403) },
            @{ Id="LS-73"; Name="TechSupport blocked from Admin-only roles (403)"; Path="/api/admin/roles"; Expected=@(403) },
            @{ Id="LS-74"; Name="TechSupport blocked from Admin-only audit logs (403)"; Path="/api/admin/audit-logs?limit=5"; Expected=@(403) },
            @{ Id="LS-75"; Name="TechSupport blocked from Admin-only login history (403)"; Path="/api/admin/login-history?limit=5"; Expected=@(403) },
            @{ Id="LS-76"; Name="TechSupport blocked from Moderator balance analytics (403)"; Path="/api/Analytics/balance"; Expected=@(403) },
            @{ Id="LS-77"; Name="TechSupport blocked from Moderator live events (403)"; Path="/api/events/admin"; Expected=@(403) },
            @{ Id="LS-78"; Name="TechSupport blocked from Moderator quest rules (403)"; Path="/api/rewardrule"; Expected=@(403) },
            @{ Id="LS-79"; Name="TechSupport blocked from Moderator story summary (403)"; Path="/api/Story/admin/summary"; Expected=@(403) }
        )
        foreach ($p in $techProbes) {
            $null = Add-ProbeResult (Invoke-ApiProbe -Id $p.Id -Group "RBAC_TechSupport" -Name $p.Name -Method "GET" -Path $p.Path -ExpectedStatuses $p.Expected -BearerToken $techToken)
        }
    }
}

# Latency NFR-03: 20 sequential probes on /api/System/version
$latencies = @()
for ($i = 1; $i -le 20; $i++) {
    $probe = Invoke-ApiProbe -Id "LAT-$i" -Group "NFR03_Latency" -Name "Latency probe #$i" -Method "GET" -Path "/api/System/version" -ExpectedStatuses @(200)
    $latencies += [double]$probe.Record.LatencyMs
}
$sorted = $latencies | Sort-Object
$p50 = $sorted[9]
$p95 = $sorted[18]
$max = $sorted[19]
$avg = [math]::Round(($latencies | Measure-Object -Average).Average, 1)

$passedCount = ($results | Where-Object { $_.Result -eq "Passed" }).Count
$failedCount = ($results | Where-Object { $_.Result -eq "Failed" }).Count

$summary = [PSCustomObject]@{
    ExecutedAtUtc = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
    BaseUrl       = $BaseUrl
    TotalProbes   = $results.Count
    Passed        = $passedCount
    Failed        = $failedCount
    LatencyNfr03  = [PSCustomObject]@{
        SampleCount = $latencies.Count
        AvgMs       = $avg
        P50Ms       = $p50
        P95Ms       = $p95
        MaxMs       = $max
        ThresholdMs = 1000
        Passed      = ($p95 -le 1000)
    }
    Probes        = $results
}

$summary | ConvertTo-Json -Depth 5 | Set-Content -Path $outputFile -Encoding UTF8
Write-Host ""
Write-Host ("=== Live Swagger Summary: {0}/{1} Passed | Latency p50={2}ms, p95={3}ms, max={4}ms ===" -f $passedCount, $results.Count, $p50, $p95, $max) -ForegroundColor Cyan
Write-Host "Saved JSON evidence to: $outputFile"

if ($failedCount -gt 0 -or $p95 -gt 1000) { exit 1 }
exit 0
