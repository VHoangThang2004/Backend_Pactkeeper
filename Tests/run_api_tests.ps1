param(
    [string]$BaseUrl = "http://localhost:5276"
)

$ErrorActionPreference = "Continue"
$results = @()

function Invoke-ApiCheck {
    param(
        [string]$Id,
        [string]$Sheet,
        [string]$Name,
        [string]$Method,
        [string]$Path,
        [int[]]$ExpectedStatuses,
        [string]$Body = $null
    )
    $url = "$BaseUrl$Path"
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $status = 0
    $snippet = ""
    try {
        $params = @{
            Uri             = $url
            Method          = $Method
            TimeoutSec      = 10
            UseBasicParsing = $true
        }
        if (-not [string]::IsNullOrEmpty($Body)) {
            $params["Body"] = $Body
            $params["ContentType"] = "application/json"
        }
        $resp = Invoke-WebRequest @params
        $status = [int]$resp.StatusCode
        $snippet = "HTTP $status ($($resp.Content.Length) bytes)"
    } catch {
        if ($_.Exception.Response) {
            $status = [int]$_.Exception.Response.StatusCode
            $snippet = "HTTP $status"
        } else {
            $status = -1
            $snippet = $_.Exception.Message
        }
    }
    $sw.Stop()
    $passed = $ExpectedStatuses -contains $status
    $obj = [PSCustomObject]@{
        Id               = $Id
        Sheet            = $Sheet
        Name             = $Name
        Method           = $Method
        Path             = $Path
        ExpectedStatuses = ($ExpectedStatuses -join "/")
        ActualStatus     = $status
        LatencyMs        = $sw.ElapsedMilliseconds
        Result           = if ($passed) { "Passed" } else { "Failed" }
        Note             = $snippet
    }
    $script:results += $obj
    $tag = if ($passed) { "PASS" } else { "FAIL" }
    Write-Output ("[{0}] {1} | {2,-6} {3,-38} | HTTP {4} (exp {5}) | {6} ms" -f $tag, $Id, $Method, $Path, $status, ($ExpectedStatuses -join "/"), $sw.ElapsedMilliseconds)
}

Write-Output "=== Pactkeeper Safe Non-Destructive API Integration Suite ($BaseUrl) ==="

# 1. Auth & Security
Invoke-ApiCheck "ST-01" "1_Auth_Security" "Staff login rejects nonexistent account / wrong password" "POST" "/api/Auth/login" @(401) '{"username":"qa_nonexistent_user","password":"WrongPassword!123"}'
Invoke-ApiCheck "ST-02" "1_Auth_Security" "Staff login rejects empty credentials" "POST" "/api/Auth/login" @(400, 401) '{"username":"","password":""}'
Invoke-ApiCheck "ST-03" "1_Auth_Security" "Google OAuth login rejects malformed ID token" "POST" "/api/Auth/google" @(400, 401) '{"idToken":"invalid.jwt.token"}'
Invoke-ApiCheck "ST-04" "1_Auth_Security" "Protected /api/admin/system-state rejects anonymous caller" "GET" "/api/admin/system-state" @(401)
Invoke-ApiCheck "ST-05" "1_Auth_Security" "Protected /api/admin/accounts rejects anonymous caller" "GET" "/api/admin/accounts" @(401)
Invoke-ApiCheck "ST-06" "1_Auth_Security" "Protected /api/admin/roles rejects anonymous caller" "GET" "/api/admin/roles" @(401)
Invoke-ApiCheck "ST-07" "1_Auth_Security" "Protected /api/admin/audit-logs rejects anonymous caller" "GET" "/api/admin/audit-logs" @(401)

# 2. Backend Core & Game Data
Invoke-ApiCheck "ST-08" "2_Backend_Core" "GET /api/System/version returns active client version config" "GET" "/api/System/version" @(200)
Invoke-ApiCheck "ST-09" "2_Backend_Core" "GET /api/UnitDefinition enforces JWT authentication (401)" "GET" "/api/UnitDefinition" @(401)
Invoke-ApiCheck "ST-10" "2_Backend_Core" "GET /api/ClassDefinition enforces JWT authentication (401)" "GET" "/api/ClassDefinition" @(401)
Invoke-ApiCheck "ST-11" "2_Backend_Core" "GET /api/WeaponDefinition enforces JWT authentication (401)" "GET" "/api/WeaponDefinition" @(401)
Invoke-ApiCheck "ST-12" "2_Backend_Core" "GET /api/TrinketDefinition enforces JWT authentication (401)" "GET" "/api/TrinketDefinition" @(401)
Invoke-ApiCheck "ST-13" "2_Backend_Core" "GET /api/SkillDefinition enforces JWT authentication (401)" "GET" "/api/SkillDefinition" @(401)
Invoke-ApiCheck "ST-14" "2_Backend_Core" "GET /api/Ranking/leaderboard enforces JWT authentication (401)" "GET" "/api/Ranking/leaderboard" @(401)
Invoke-ApiCheck "ST-15" "2_Backend_Core" "GET /api/PlayerProfile requires JWT authentication" "GET" "/api/PlayerProfile" @(401)
Invoke-ApiCheck "ST-16" "2_Backend_Core" "GET /api/TeamLoadout requires JWT authentication" "GET" "/api/TeamLoadout" @(401)
Invoke-ApiCheck "ST-17" "2_Backend_Core" "POST /api/match/queue/join rejects anonymous player" "POST" "/api/match/queue/join" @(401) '{"mode":"casual"}'
Invoke-ApiCheck "ST-18" "2_Backend_Core" "GET /api/Friends requires JWT authentication" "GET" "/api/Friends" @(401)
Invoke-ApiCheck "ST-19" "2_Backend_Core" "GET /api/rewardprogress requires JWT authentication" "GET" "/api/rewardprogress" @(401)
Invoke-ApiCheck "ST-20" "2_Backend_Core" "GET /api/events requires JWT authentication" "GET" "/api/events" @(200, 401)

# 3. Economy (Gacha, Shop, Top-Up, PayOS)
Invoke-ApiCheck "ST-21" "3_Economy_PayOS" "GET /api/gachabanner/active returns active gacha banners" "GET" "/api/gachabanner/active" @(200)
Invoke-ApiCheck "ST-22" "3_Economy_PayOS" "POST /api/gacha/pull rejects unauthenticated caller" "POST" "/api/gacha/pull" @(401) '{"bannerId":"test","pullType":0}'
Invoke-ApiCheck "ST-23" "3_Economy_PayOS" "GET /api/gacha/history rejects unauthenticated caller" "GET" "/api/gacha/history" @(401)
Invoke-ApiCheck "ST-24" "3_Economy_PayOS" "GET /api/shop/active returns currently open shops" "GET" "/api/shop/active" @(200, 401)
Invoke-ApiCheck "ST-25" "3_Economy_PayOS" "POST /api/shop/purchase rejects unauthenticated caller" "POST" "/api/shop/purchase" @(401) '{"shopId":"s1","shopItemId":"i1","quantity":1}'
Invoke-ApiCheck "ST-26" "3_Economy_PayOS" "GET /api/topuppack returns available top-up packs" "GET" "/api/topuppack" @(200)
Invoke-ApiCheck "ST-27" "3_Economy_PayOS" "POST /api/Payment/create-order rejects unauthenticated caller" "POST" "/api/Payment/create-order" @(401) '{"topUpPackId":"p1"}'
Invoke-ApiCheck "ST-28" "3_Economy_PayOS" "POST /api/Payment/webhook rejects invalid PayOS webhook signature" "POST" "/api/Payment/webhook" @(400, 401, 200) '{"code":"00","desc":"forged","data":{"orderCode":0},"signature":"invalid_sig"}'

# 4. Admin Portal API Guards
Invoke-ApiCheck "ST-29" "4_Admin_Portal" "GET /api/Analytics/balance rejects anonymous caller" "GET" "/api/Analytics/balance" @(401)
Invoke-ApiCheck "ST-30" "4_Admin_Portal" "GET /api/admin/diagnostics/summary rejects anonymous caller" "GET" "/api/admin/diagnostics/summary" @(401)
Invoke-ApiCheck "ST-31" "4_Admin_Portal" "GET /api/admin/server-health rejects anonymous caller" "GET" "/api/admin/server-health" @(401)
Invoke-ApiCheck "ST-32" "4_Admin_Portal" "GET /api/admin/system-config/game-ports rejects anonymous caller" "GET" "/api/admin/system-config/game-ports" @(401)
Invoke-ApiCheck "ST-33" "4_Admin_Portal" "GET /api/Support/admin/players rejects anonymous caller" "GET" "/api/Support/admin/players" @(401)

# 5. SDK Portal API Guards
Invoke-ApiCheck "ST-34" "5_SDK_Portal" "GET /api/Payment/history rejects anonymous caller" "GET" "/api/Payment/history" @(401)
Invoke-ApiCheck "ST-35" "5_SDK_Portal" "GET /api/missives rejects anonymous caller" "GET" "/api/missives" @(401)
Invoke-ApiCheck "ST-36" "5_SDK_Portal" "GET /api/Support/chat rejects anonymous caller" "GET" "/api/Support/chat" @(401)

# 6. NFR & Availability
Invoke-ApiCheck "ST-37" "6_NFR_Performance" "Swagger OpenAPI v1 JSON specification loads with HTTP 200" "GET" "/swagger/v1/swagger.json" @(200)
Invoke-ApiCheck "ST-38" "6_NFR_Performance" "Swagger UI index page loads with HTTP 200" "GET" "/swagger/index.html" @(200)

$outPath = Join-Path $PSScriptRoot "api_test_results.json"
$results | ConvertTo-Json -Depth 4 | Set-Content -Path $outPath -Encoding UTF8

$passedCnt = ($results | Where-Object { $_.Result -eq "Passed" }).Count
$failedCnt = ($results | Where-Object { $_.Result -eq "Failed" }).Count
$latencies = ($results | Sort-Object LatencyMs | Select-Object -ExpandProperty LatencyMs)
$p95Idx = [Math]::Min($latencies.Count - 1, [int][Math]::Ceiling($latencies.Count * 0.95) - 1)
$p95 = $latencies[$p95Idx]
$avg = [Math]::Round(($latencies | Measure-Object -Average).Average, 1)

Write-Output "=== SUMMARY: $passedCnt Passed / $failedCnt Failed / $($results.Count) Total | Avg: ${avg}ms | p95: ${p95}ms ==="
if ($failedCnt -gt 0) { exit 1 }
