# P02 / V02 request log.
# Runs a fixed list of real HTTP requests against a RUNNING Development host and records the
# expected and the observed result of each one. It creates only shipments whose reference starts
# with V02-<run tag>, so it can be run more than once.
#
# Usage (host running in Development, .env loaded in this window, dev database migrated):
#   powershell -ExecutionPolicy Bypass -File v02-requests.ps1 -Base http://localhost:5000

param(
  [string]$Base = "http://localhost:5000",
  [string]$Out  = "D:\Work\AA_intern\P02_evidence\v02-requests.log"
)

if (-not $env:SEED_USER_PASSWORD) { throw "SEED_USER_PASSWORD is not set. Load .env in this window first." }

$lines = New-Object System.Collections.Generic.List[string]
$script:fail = 0
$script:total = 0
$tag = Get-Date -Format "MMddHHmmss"

function Say([string]$text) { $lines.Add($text); Write-Host $text }

function Send([string]$method, [string]$path, [string]$token, $body, [string]$raw = $null) {
  $headers = @{}
  if ($token) { $headers["Authorization"] = "Bearer $token" }
  $args2 = @{ UseBasicParsing = $true; Method = $method; Uri = "$Base$path"; Headers = $headers }
  if ($null -ne $raw) {
    $args2["ContentType"] = "text/csv"
    $args2["Body"] = [System.Text.Encoding]::UTF8.GetBytes($raw)
  } elseif ($null -ne $body) {
    $args2["ContentType"] = "application/json"
    $args2["Body"] = ($body | ConvertTo-Json -Depth 8)
  }
  try {
    $r = Invoke-WebRequest @args2
    $code = [int]$r.StatusCode
    $text = $r.Content
  } catch {
    $resp = $_.Exception.Response
    if ($null -eq $resp) { throw }
    $code = [int]$resp.StatusCode
    $text = ""
    try { $text = (New-Object System.IO.StreamReader($resp.GetResponseStream())).ReadToEnd() } catch { }
  }
  $json = $null
  try { $json = $text | ConvertFrom-Json } catch { }
  [pscustomobject]@{ Code = $code; Text = $text; Json = $json }
}

function Check([string]$id, [string]$what, [int]$expected, $res) {
  $script:total++
  $ok = ($res.Code -eq $expected)
  if (-not $ok) { $script:fail++ }
  $short = ($res.Text -replace "\s+", " ")
  if ($short.Length -gt 150) { $short = $short.Substring(0, 150) + "..." }
  $mark = "FAIL"; if ($ok) { $mark = "PASS" }
  Say ("[{0}] {1} {2} | expected {3} got {4} | {5}" -f $mark, $id, $what, $expected, $res.Code, $short)
}

function Assert([string]$id, [string]$what, [bool]$condition) {
  $script:total++
  if (-not $condition) { $script:fail++ }
  $mark = "FAIL"; if ($condition) { $mark = "PASS" }
  Say ("[{0}] {1} {2}" -f $mark, $id, $what)
}

function Token([string]$user) {
  $r = Send "POST" "/api/v1/auth/token" $null @{ userName = $user; password = $env:SEED_USER_PASSWORD }
  if ($r.Code -ne 200) { throw "Sign-in failed for $user (status $($r.Code)). Is the host running in Development?" }
  $r.Json.accessToken
}

function Manual([string]$ext, [string]$rev = "1", [string]$site = "NORTH-DC", [string]$qty = "10", [string]$unit = "CASE",
                [string]$start = "2026-11-21T11:00:00+05:30", [string]$end = "2026-11-21T15:00:00+05:30", [string]$reason = $null) {
  @{ sourceMessageId = "MSG-$ext-$rev"; externalShipmentId = $ext; sourceRevision = $rev; originSiteRef = $site
     destinationRef = "STORE-12"; warehouseReadyAt = "2026-11-21T09:00:00+05:30"
     deliveryWindow = @{ start = $start; end = $end; timeZone = "Asia/Kolkata" }
     lines = @(@{ externalLineId = "10"; quantity = $qty; unit = $unit }); changeReason = $reason }
}

$csvHeader = "source_message_id,external_shipment_id,source_revision,origin_site,destination,warehouse_ready_at,window_start,window_end,time_zone,external_line_id,quantity,unit,change_reason"
function CsvRow([string]$ext, [string]$rev = "1", [string]$site = "NORTH-DC", [string]$qty = "10", [string]$unit = "CASE", [string]$zone = "Asia/Kolkata") {
  "MSG-1,$ext,$rev,$site,STORE-12,2026-11-21T09:00:00+05:30,2026-11-21T11:00:00+05:30,2026-11-21T15:00:00+05:30,$zone,10,$qty,$unit,"
}
function Csv([string[]]$rows) { $csvHeader + "`r`n" + ($rows -join "`r`n") + "`r`n" }
function ShipmentsOf([string]$token, [string]$ext) { (Send "GET" "/api/v1/shipments?externalShipmentId=$ext" $token $null).Json }

Say "P02 / V02 request log   $(Get-Date -Format s)   host $Base   run tag $tag"
Say "All users and data are synthetic."
Say ""

$admin = Token "admin.a"; $planner = Token "planner.north"; $driver = Token "driver.north"
$auditor = Token "auditor.a"; $adminB = Token "admin.b"

$totalBefore = (Send "GET" "/api/v1/shipments?pageSize=1" $admin $null).Json.total
$importsBefore = (Send "GET" "/api/v1/shipment-imports?pageSize=1" $admin $null).Json.total
Say "Row counts before: shipments=$totalBefore receipts=$importsBefore (visible to admin.a)"

# --- A. Fixture A1: intake once, replay, then a changed quantity under the same revision
Say "--- A. Fixture A1 (SO-7082 style: 10 CASE, NORTH-DC, window 11:00-15:00 Asia/Kolkata)"
$a = "V02-$tag-A"
$r1 = Send "POST" "/api/v1/shipments" $planner (Manual $a)
Check "A1" "first intake of the request (manual)" 201 $r1
$first = $r1.Json.importId
$r2 = Send "POST" "/api/v1/shipments" $planner (Manual $a)
Check "A2" "identical retry returns the existing result" 200 $r2
Assert "A3" "retry points to the ORIGINAL receipt and says Replay" (($r2.Json.outcome -eq "Replay") -and ($r2.Json.originalImportId -eq $first))
$r3 = Send "POST" "/api/v1/shipments" $planner (Manual $a "1" "NORTH-DC" "99")
Check "A4" "same revision, changed quantity" 409 $r3
Assert "A5" "held as DIVERGENT_REPLAY, open for review" (($r3.Json.reasons[0].code -eq "DIVERGENT_REPLAY") -and ($r3.Json.reviewState -eq "Open"))
$s = (ShipmentsOf $planner $a)
Assert "A6" "exactly one shipment, authorized 10, unplanned 10" (($s.total -eq 1) -and ($s.items[0].lines[0].authorizedQuantity -eq "10") -and ($s.items[0].lines[0].unplannedQuantity -eq "10"))
Assert "A7" "window kept with the site offset" ($s.items[0].currentWindow.start -eq "2026-11-21T11:00:00+05:30")
$rev = (Send "GET" "/api/v1/shipments/$($s.items[0].id)/revisions" $planner $null).Json
Assert "A8" "revision history holds one revision" (@($rev).Count -eq 1)

# --- B. Manual and CSV go through the same rules
Say "--- B. Manual and CSV equivalence"
$b = "V02-$tag-B"
Check "B1" "manual intake on the MANUAL connection" 201 (Send "POST" "/api/v1/shipments" $admin (Manual $b))
$fileRes = Send "POST" "/api/v1/shipment-imports?connection=WH1&fileName=v02-b.csv" $admin $null (Csv @((CsvRow $b)))
Check "B2" "equivalent CSV on the WH1 connection" 200 $fileRes
Assert "B3" "CSV receipt says Created and carries a SHA-256" (($fileRes.Json.items[0].outcome -eq "Created") -and ($fileRes.Json.fileSha256.Length -eq 64))
$both = (ShipmentsOf $admin $b).items
$m = $both | Where-Object { $_.connectionCode -eq "MANUAL" }
$c = $both | Where-Object { $_.connectionCode -eq "WH1" }
$shapeM = "$($m.originSiteCode)|$($m.destinationRef)|$($m.status)|$($m.warehouseReadyAt)|$($m.currentWindow.start)|$($m.currentWindow.end)|$($m.lines[0].authorizedQuantity)|$($m.lines[0].unit)"
$shapeC = "$($c.originSiteCode)|$($c.destinationRef)|$($c.status)|$($c.warehouseReadyAt)|$($c.currentWindow.start)|$($c.currentWindow.end)|$($c.lines[0].authorizedQuantity)|$($c.lines[0].unit)"
Assert "B4" "normalized commitments are identical ($shapeM)" ($shapeM -eq $shapeC)
$badM = Send "POST" "/api/v1/shipments" $admin (Manual "V02-$tag-B2" "1" "NORTH-DC" "10" "PALLET")
$badC = Send "POST" "/api/v1/shipment-imports?connection=WH1" $admin $null (Csv @((CsvRow "V02-$tag-B3" "1" "NORTH-DC" "10" "PALLET")))
Check "B5" "unsupported unit, manual" 400 $badM
Assert "B6" "same reason code on both paths (UNIT_MAPPING_REQUIRED) and CSV row kept" (($badM.Json.reasons[0].code -eq "UNIT_MAPPING_REQUIRED") -and ($badC.Json.items[0].reasons[0].code -eq "UNIT_MAPPING_REQUIRED") -and ($badC.Json.items[0].reasons[0].row -eq 2))
Assert "B7" "nothing was created for the unmapped requests" (((ShipmentsOf $admin "V02-$tag-B2").total -eq 0) -and ((ShipmentsOf $admin "V02-$tag-B3").total -eq 0))
$zone = Send "POST" "/api/v1/shipments" $admin (Manual "V02-$tag-B4" "1" "NORTH-DC" "10" "CASE")
$zoneBad = Send "POST" "/api/v1/shipment-imports?connection=WH1" $admin $null (Csv @((CsvRow "V02-$tag-B5" "1" "NORTH-DC" "10" "CASE" "Mars/Olympus")))
Assert "B8" "unknown time zone surfaces UNKNOWN_TIME_ZONE" ($zoneBad.Json.items[0].reasons[0].code -eq "UNKNOWN_TIME_ZONE")

# --- C. Source revisions
Say "--- C. Source revisions"
$cx = "V02-$tag-C"
Check "C1" "revision 2 arrives first" 201 (Send "POST" "/api/v1/shipments" $planner (Manual $cx "2" "NORTH-DC" "12"))
$stale = Send "POST" "/api/v1/shipments" $planner (Manual $cx "1" "NORTH-DC" "10")
Check "C2" "older revision 1 arrives later" 409 $stale
Assert "C3" "held as STALE_REVISION and the applied shipment is unchanged" (($stale.Json.reasons[0].code -eq "STALE_REVISION") -and ((ShipmentsOf $planner $cx).items[0].lines[0].authorizedQuantity -eq "12"))
Check "C4" "revision 3 with a reason and a new window" 200 (Send "POST" "/api/v1/shipments" $planner (Manual $cx "3" "NORTH-DC" "8" "CASE" "2026-11-21T12:00:00+05:30" "2026-11-21T16:00:00+05:30" "V02 customer moved the slot"))
$cs = (ShipmentsOf $planner $cx).items[0]
Assert "C5" "current is revision 3, authorized 8; original quantity 12 and original window 11:00 retained" (($cs.currentSourceRevision -eq "3") -and ($cs.lines[0].authorizedQuantity -eq "8") -and ($cs.lines[0].originalQuantity -eq "12") -and ($cs.originalWindow.start -eq "2026-11-21T11:00:00+05:30") -and ($cs.currentWindow.start -eq "2026-11-21T12:00:00+05:30"))
$crev = (Send "GET" "/api/v1/shipments/$($cs.id)/revisions" $planner $null).Json
Assert "C6" "history lists revisions 2 and 3 with the reason" ((@($crev).Count -eq 2) -and ($crev[1].changeReason -eq "V02 customer moved the slot"))
$review = Send "POST" "/api/v1/shipment-import-items/$($stale.Json.id)/review" $planner @{ expectedVersion = 1; note = "V02 source is behind, nothing to apply" }
Check "C7" "a person records the decision for the held item" 200 $review
Check "C8" "the same item cannot be reviewed twice" 409 (Send "POST" "/api/v1/shipment-import-items/$($stale.Json.id)/review" $planner @{ expectedVersion = 2; note = "again" })

# --- D. Independent connection with the same reference
Say "--- D. Independent connection"
$d = "V02-$tag-D"
Check "D1" "WH1 file" 200 (Send "POST" "/api/v1/shipment-imports?connection=WH1" $admin $null (Csv @((CsvRow $d))))
$d2 = Send "POST" "/api/v1/shipment-imports?connection=WH2" $admin $null (Csv @((CsvRow $d)))
Assert "D2" "WH2 with the same reference is its own Created shipment" ($d2.Json.items[0].outcome -eq "Created")
Assert "D3" "two shipments exist for that reference" ((ShipmentsOf $admin $d).total -eq 2)
$again = Send "POST" "/api/v1/shipment-imports?connection=WH1" $admin $null (Csv @((CsvRow $d)))
Assert "D4" "re-sending the WH1 file creates nothing new" (($again.Json.counts.replay -eq 1) -and ($again.Json.counts.created -eq 0) -and ((ShipmentsOf $admin $d).total -eq 2))

# --- E. Files with mixed rows, limits
Say "--- E. File decisions and limits"
$e1 = "V02-$tag-E1"; $e2 = "V02-$tag-E2"; $e3 = "V02-$tag-E3"
$mixed = Send "POST" "/api/v1/shipment-imports?connection=WH1&fileName=v02-mixed.csv" $admin $null (Csv @((CsvRow $e1), (CsvRow $e2 "1" "MARS-DC"), (CsvRow $e3 "1" "NORTH-DC" "5" "PALLET")))
Check "E1" "file with one good row and two unmapped rows" 200 $mixed
Assert "E2" "receipt counts: 1 created, 2 mapping required" (($mixed.Json.counts.created -eq 1) -and ($mixed.Json.counts.mappingRequired -eq 2))
$reasonCodes = (($mixed.Json.items | ForEach-Object { $_.reasons } | ForEach-Object { $_.code }) -join ",")
Assert "E3" "reasons name the problem ($reasonCodes)" (($reasonCodes -match "ORIGIN_SITE_UNRESOLVED") -and ($reasonCodes -match "UNIT_MAPPING_REQUIRED"))
$before = (Send "GET" "/api/v1/shipments?pageSize=1" $admin $null).Json.total
Check "E4" "over-size file (300000 bytes)" 413 (Send "POST" "/api/v1/shipment-imports?connection=WH1" $admin $null ('x' * 300000))
$many = Csv @(1..501 | ForEach-Object { CsvRow "V02-$tag-M$_" })
Check "E5" "over-limit file (501 rows, limit 500)" 400 (Send "POST" "/api/v1/shipment-imports?connection=WH1" $admin $null $many)
Check "E6" "unsupported mapping: required columns missing" 400 (Send "POST" "/api/v1/shipment-imports?connection=WH1" $admin $null "external_shipment_id,quantity`r`nX,1`r`n")
Check "E7" "broken CSV quoting" 400 (Send "POST" "/api/v1/shipment-imports?connection=WH1" $admin $null ($csvHeader + "`r`n`"unclosed,1`r`n"))
$after = (Send "GET" "/api/v1/shipments?pageSize=1" $admin $null).Json.total
Assert "E8" "refused files created no shipments (before=$before after=$after)" ($before -eq $after)

# --- F. Scope and roles
Say "--- F. Scope and roles"
$f = "V02-$tag-F"
Check "F1" "admin.a creates a SOUTH-DC shipment" 201 (Send "POST" "/api/v1/shipments" $admin (Manual $f "1" "SOUTH-DC"))
$fid = (ShipmentsOf $admin $f).items[0].id
$refused = Send "POST" "/api/v1/shipments" $planner (Manual "V02-$tag-F2" "1" "SOUTH-DC")
$unknown = Send "POST" "/api/v1/shipments" $planner (Manual "V02-$tag-F3" "1" "MARS-DC")
Assert "F2" "planner.north: SOUTH-DC is answered exactly like an unknown site (400, same code and message)" (($refused.Code -eq 400) -and ($refused.Json.reasons[0].code -eq $unknown.Json.reasons[0].code) -and ($refused.Json.reasons[0].message -eq $unknown.Json.reasons[0].message))
Check "F3" "planner.north cannot read the SOUTH-DC shipment" 404 (Send "GET" "/api/v1/shipments/$fid" $planner $null)
Assert "F4" "planner.north list does not contain it" ((ShipmentsOf $planner $f).total -eq 0)
$hijack = Send "POST" "/api/v1/shipments" $planner (Manual $f "1" "NORTH-DC")
Assert "F5" "planner.north cannot take over that reference from NORTH-DC (409, no ids revealed)" (($hijack.Code -eq 409) -and ($hijack.Json.reasons[0].code -eq "SHIPMENT_SITE_NOT_PERMITTED") -and ($null -eq $hijack.Json.shipmentId))
Check "F6" "admin.b cannot read it" 404 (Send "GET" "/api/v1/shipments/$fid" $adminB $null)
Assert "F7" "admin.b list and export contain nothing of organization A" (((ShipmentsOf $adminB $f).total -eq 0) -and (-not ((Send "GET" "/api/v1/shipments/export" $adminB $null).Text -match "V02-")))
Assert "F8" "planner.north export excludes SOUTH-DC" (-not ((Send "GET" "/api/v1/shipments/export" $planner $null).Text -match [regex]::Escape($f)))
Check "F9" "auditor.a can read" 200 (Send "GET" "/api/v1/shipments" $auditor $null)
Check "F10" "auditor.a cannot submit" 403 (Send "POST" "/api/v1/shipments" $auditor (Manual "V02-$tag-F4"))
Check "F11" "driver.north cannot read shipments" 403 (Send "GET" "/api/v1/shipments" $driver $null)
Check "F12" "driver.north cannot submit" 403 (Send "POST" "/api/v1/shipments" $driver (Manual "V02-$tag-F5"))
Check "F13" "no token" 401 (Send "GET" "/api/v1/shipments" $null $null)
Check "F14" "no token, submit" 401 (Send "POST" "/api/v1/shipments" $null (Manual "V02-$tag-F6"))
Check "F15" "malformed JSON" 400 (Send "POST" "/api/v1/shipments" $admin $null)

# --- G. Audit
Say "--- G. Audit"
function ActionsFor([string]$entityId) { @((Send "GET" "/api/v1/audit-events?entityId=$entityId" $admin $null).Json.items | ForEach-Object { $_.action }) }
Assert "G1" "shipment.create is audited for the A1 shipment" ((ActionsFor $s.items[0].id) -contains "shipment.create")
Assert "G2" "shipment.revise is audited for the revised shipment" ((ActionsFor $cs.id) -contains "shipment.revise")
Assert "G3" "the receipt submission is audited" ((ActionsFor $r1.Json.importId) -contains "shipment_import.submit")
Assert "G4" "the conflict and the held decisions are audited" (((ActionsFor $r3.Json.id) -contains "shipment_import_item.conflict") -and ((ActionsFor $stale.Json.id) -contains "shipment_import_item.held"))
Assert "G5" "the review decision is audited" ((ActionsFor $stale.Json.id) -contains "shipment_import_item.review")

$totalAfter = (Send "GET" "/api/v1/shipments?pageSize=1" $admin $null).Json.total
$importsAfter = (Send "GET" "/api/v1/shipment-imports?pageSize=1" $admin $null).Json.total
Say ""
Say "Row counts after: shipments=$totalAfter receipts=$importsAfter (visible to admin.a)"
Say ("SUMMARY checks={0} failed={1}" -f $script:total, $script:fail)
Say ("V02 REQUEST LOG RESULT: " + $(if ($script:fail -eq 0) { "PASS" } else { "FAIL" }))
New-Item -ItemType Directory -Force -Path (Split-Path $Out) | Out-Null
$lines | Out-File $Out -Encoding utf8
Write-Host "Saved to $Out"
if ($script:fail -ne 0) { exit 1 }
