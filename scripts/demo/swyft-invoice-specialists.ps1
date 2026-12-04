<#
.SYNOPSIS
    Builds the "6. Invoice Specialists" demo: a lead agent that calls two specialist agents, and the workflow that runs it. DEVELOPMENT ONLY.
.DESCRIPTION
    File: scripts/demo/swyft-invoice-specialists.ps1 (build-agents-as-tools, queue step 17.1b). PowerShell 5.1 compatible.

    Everything goes through the platform's own HTTP routes as one user holding a dev token from POST /api/v1/dev-auth/token
    (Development hosts only). It never writes SQL and never publishes: the tenant setting "Require a second person" is on, so a
    different person publishes in the Console. It is idempotent and meant to be run TWICE:
      Run 1  makes the two specialist agents as drafts (and stops, printing what to publish).
      Run 2  (after both specialists are published) makes the lead agent with both specialists pinned, the workflow draft, its input
             queue and Queue trigger. Run it a third time after the lead is published if you want the workflow to pin the published lead.

    What it makes (in -ProjectId):
      Agent "PO matcher"        read-only SQL on the ERP connection. Reads poNumber, amount, lines; returns matched, priceDiffPercent, reason.
      Agent "Vendor checker"    read-only SQL on the ERP connection. Reads vendorCode, vendor; returns known, onHold, reason.
      Agent "Invoice review lead"  no tools of its own; may call the two specialists. Returns decision (pay or review) and reason.
      Workflow "6. Invoice Specialists":
          Invoice review lead --(decision = pay)--> Add to queue (ready to pay) -> Done
                              --(otherwise)------> Human approval -> Done
                              --(step failed)----> Failed
      Input queue -InputQueueName with a Queue trigger (each item starts one run, input.payload = the item content).
.PARAMETER BaseUrl
    The Platform API base address (the side-port app is http://localhost:8800). Required. Never the owner's port 5000 services.
.PARAMETER ProjectId
    The project the agents and workflow are created in.
.PARAMETER ErpConnectionId
    The approved, project-linked SQL connection to the demo ERP database the specialists read (read-only operations only).
.PARAMETER TenantId
    Tenant for the dev token. Default: Dev Tenant.
.PARAMETER UserId
    The maker. Default: Alice Admin (22222222-2222-2222-2222-222222222301).
.PARAMETER PublisherHint
    Printed as the second person who publishes. Default: Maya Approver.
.PARAMETER WorkflowName
    Default "6. Invoice Specialists".
.PARAMETER InputQueueName
    The workflow's own input queue (created when missing). Default "Swyft Specialists invoices".
.PARAMETER ReadyQueueName
    Where "pay" decisions go (created when missing). Default "Swyft Router ready to pay".
.PARAMETER SourceQueueName
    Where -FeedInvoices copies invoice items from. Default "Swyft Demo invoices".
.PARAMETER FeedInvoices
    Copy the newest N invoice items into the input queue (only after the workflow is promoted).
.PARAMETER NewLeadDraft
    Save a new draft of the lead even when it is already published (to apply changed instructions or limits); publish it again afterwards.
.PARAMETER SaveNewDraft
    Save a new workflow draft even when the workflow already has versions (for example to pin the lead once it is published).
.EXAMPLE
    .\scripts\demo\swyft-invoice-specialists.ps1 -BaseUrl http://localhost:8800 -ProjectId 8c74e520-f5e4-456b-baa1-c7ddd531c2ce -ErpConnectionId 4e33fd31-a95a-463c-8ac3-f47822e36fc4
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$BaseUrl,
    [Parameter(Mandatory = $true)][Guid]$ProjectId,
    [Parameter(Mandatory = $true)][Guid]$ErpConnectionId,
    [Guid]$TenantId = [Guid]'11111111-1111-1111-1111-111111111111',
    [Guid]$UserId = [Guid]'22222222-2222-2222-2222-222222222301',
    [string]$PublisherHint = 'Maya Approver (22222222-2222-2222-2222-222222222304)',
    [string]$WorkflowName = '6. Invoice Specialists',
    [string]$InputQueueName = 'Swyft Specialists invoices',
    [string]$ReadyQueueName = 'Swyft Router ready to pay',
    [string]$SourceQueueName = 'Swyft Demo invoices',
    [int]$FeedInvoices = 0,
    [switch]$SaveNewDraft,
    [switch]$NewLeadDraft
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$baseUri = $null
if (-not [Uri]::TryCreate($BaseUrl, [UriKind]::Absolute, [ref]$baseUri)) { throw "BaseUrl '$BaseUrl' is not an absolute address." }
if (@('localhost', '127.0.0.1', '[::1]', '::1') -notcontains $baseUri.Host) { throw "BaseUrl must be this machine (a dev token is sent)." }
if ($baseUri.Port -eq 5000) { throw "Port 5000 is the owner's Platform API. Use the side-port app (8800)." }

$script:Token = $null
$script:Done = New-Object System.Collections.Generic.List[string]
$script:Manual = New-Object System.Collections.Generic.List[string]

# Prints a progress line.
function Write-Step { param([string]$Message) Write-Host "[specialists] $Message" }

# Calls one platform route and returns the parsed JSON, or $null for an empty answer. Never prints the token.
# Steps: add the bearer token, send JSON as UTF-8, on an HTTP error throw the status and the problem title.
function Invoke-Api {
    param([string]$Method, [string]$Path, $Body = $null)
    $req = @{ Method = $Method; Uri = ($BaseUrl.TrimEnd('/') + $Path); UseBasicParsing = $true; TimeoutSec = 60; Headers = @{} }
    if ($script:Token) { $req.Headers['Authorization'] = "Bearer $($script:Token)" }
    if ($null -ne $Body) {
        $req['ContentType'] = 'application/json; charset=utf-8'
        $req['Body'] = [System.Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 20 -Compress))
    }
    try {
        $resp = Invoke-WebRequest @req
        if ([string]::IsNullOrWhiteSpace($resp.Content)) { return $null }
        return ($resp.Content | ConvertFrom-Json)
    } catch [System.Net.WebException] {
        $r = $_.Exception.Response
        if ($null -eq $r) { throw "$Method $Path failed: $($_.Exception.Message)" }
        $text = ''
        try { $text = (New-Object System.IO.StreamReader($r.GetResponseStream())).ReadToEnd() } catch { }
        $title = $text
        try {
            $p = $text | ConvertFrom-Json
            if ($p.PSObject.Properties['title']) { $title = $p.title }
            if ($p.PSObject.Properties['detail'] -and $p.detail) { $title = "$title $($p.detail)" }
            if ($p.PSObject.Properties['errors'] -and $p.errors) { $title = "$title $($p.errors | ConvertTo-Json -Depth 5 -Compress)" }
        } catch { }
        throw "$Method $Path failed with HTTP $([int]$r.StatusCode): $title"
    }
}

# Returns the items of a list answer (an array or a { items } page).
function Get-Items {
    param($Result)
    if ($null -eq $Result) { return @() }
    if ($Result -is [System.Management.Automation.PSCustomObject] -and $Result.PSObject.Properties['items']) { return @($Result.items) }
    return @($Result)
}

# Reads a property or $null (strict-mode safe).
function Get-Prop { param($Object, [string]$Name) if ($null -ne $Object -and $Object.PSObject.Properties[$Name]) { return $Object.$Name } return $null }

# Finds a project agent by name (not archived), or $null.
function Find-Agent {
    param([string]$Name)
    $all = @(Get-Items (Invoke-Api -Method GET -Path "/api/v1/agents?projectId=$ProjectId&pageSize=200"))
    return @($all | Where-Object { $_.name -eq $Name -and "$(Get-Prop $_ 'projectId')" -eq "$ProjectId" -and -not (Get-Prop $_ 'archivedAt') }) | Select-Object -First 1
}

# Makes an agent with one draft when it does not exist yet; returns the agent row.
# Steps: find by name; otherwise POST the agent, then PUT its first draft with the given body; read the row back.
function Initialize-Agent {
    param([string]$Name, [string]$Description, [hashtable]$Draft)
    $agent = Find-Agent $Name
    if ($null -ne $agent) { $script:Done.Add("reused agent '$Name'"); return $agent }
    Write-Step "Creating agent '$Name' (draft)"
    $made = Invoke-Api -Method POST -Path '/api/v1/agents' -Body @{ projectId = "$ProjectId"; name = $Name; description = $Description }
    Invoke-Api -Method PUT -Path "/api/v1/agents/$($made.agentId)/draft" -Body $Draft | Out-Null
    $script:Done.Add("created agent '$Name' as a draft")
    return (Find-Agent $Name)
}

# Step 0: dev token and a check that this host has the agents-as-tools routes (the side-port app started from C:\wt\agtools).
Write-Step "Signing in as $UserId on $BaseUrl"
$script:Token = (Invoke-Api -Method POST -Path '/api/v1/dev-auth/token' -Body @{ userId = "$UserId"; tenantId = "$TenantId" }).accessToken
if (-not $script:Token) { throw 'The dev token route returned no accessToken.' }
try { Invoke-Api -Method GET -Path '/api/v1/agents/kinds' | Out-Null } catch { throw "This API has no agents-as-tools routes. Start the side-port app from the branch: .\scripts\dev-side-port-up.ps1 -Worktree C:\wt\agtools" }

$sqlRead = @(@{ capabilityKey = 'sql'; connectionId = "$ErpConnectionId"; allowedOperations = @('describe_schema', 'read_table', 'query') })

# Step 1: the two specialists (read-only SQL, typed contracts).
$poMatcher = Initialize-Agent -Name 'PO matcher' -Description 'Checks an invoice against its purchase order in the ERP.' -Draft @{
    systemInstructions = "You check one supplier invoice against its purchase order in the ERP database.`n1. If poNumber is empty, return matched=false and reason 'No purchase order number'.`n2. Use describe_schema once, then read the purchase order and its lines with query or read_table.`n3. Compare the invoice amount and lines with the purchase order. priceDiffPercent is (invoice - PO) / PO * 100, rounded to one decimal.`n4. matched is true only when the PO exists, is open, and the difference is within 2%.`nYou only read. Submit the result with submit_result."
    modelAlias = 'standard'; maxIterations = 8; maxContextTokens = 32000; toolVersionIds = @(); maxToolCallsPerResponse = 4; maxToolCallsPerNode = 12
    inputSchemaJson = '{"type":"object","properties":{"poNumber":{"type":["string","null"]},"amount":{"type":["number","string"]},"lines":{}},"required":["amount"]}'
    outputSchemaJson = '{"type":"object","properties":{"matched":{"type":"boolean"},"priceDiffPercent":{"type":["number","null"]},"reason":{"type":"string","maxLength":300}},"required":["matched","reason"]}'
    capabilities = $sqlRead
}
$vendorChecker = Initialize-Agent -Name 'Vendor checker' -Description 'Checks that a vendor is known and not on hold in the ERP.' -Draft @{
    systemInstructions = "You check one vendor in the ERP database.`n1. Use describe_schema once, then find the vendor by vendorCode (or by name when there is no code).`n2. known is true when the vendor exists. onHold is true when its status says it is blocked or on hold.`nYou only read. Submit the result with submit_result."
    modelAlias = 'standard'; maxIterations = 6; maxContextTokens = 24000; toolVersionIds = @(); maxToolCallsPerResponse = 4; maxToolCallsPerNode = 8
    inputSchemaJson = '{"type":"object","properties":{"vendorCode":{"type":["string","null"]},"vendor":{"type":["string","null"]}}}'
    outputSchemaJson = '{"type":"object","properties":{"known":{"type":"boolean"},"onHold":{"type":"boolean"},"reason":{"type":"string","maxLength":300}},"required":["known","onHold","reason"]}'
    capabilities = $sqlRead
}

$poPublished = Get-Prop $poMatcher 'latestPublishedVersionId'
$vendorPublished = Get-Prop $vendorChecker 'latestPublishedVersionId'
if (-not $poPublished -or -not $vendorPublished) {
    foreach ($a in @($poMatcher, $vendorChecker)) {
        if (-not (Get-Prop $a 'latestPublishedVersionId')) { $script:Manual.Add("PUBLISH '$($a.name)': Agent Hub > Agents > $($a.name) > Publish, as $PublisherHint.") }
    }
    $script:Manual.Add('Then run this script again: the lead agent can only pin published specialists.')
} else {
    # Step 2: the lead, with both specialists pinned (a draft save with the pin list; the server checks read-only, schemas, depth).
    $pins = @("$poPublished", "$vendorPublished")
    $lead = Find-Agent 'Invoice review lead'
    $leadDraft = @{
        systemInstructions = "You decide whether one supplier invoice can be paid.`nAsk the agents you can call: one checks the purchase order, one checks the vendor. Give each only the fields it reads.`nDecide 'pay' only when the purchase order matched and the vendor is known and not on hold. Otherwise decide 'review'.`nreason is one short sentence a buyer understands. Submit the result with submit_result."
        # The specialists spend from this step's allowance (shared, never reset): model turns come from the lead's maxIterations and
        # tool calls from its maxToolCallsPerNode, so both must cover the lead plus every specialist call.
        modelAlias = 'standard'; maxIterations = 24; maxContextTokens = 32000; toolVersionIds = @(); maxToolCallsPerResponse = 2; maxToolCallsPerNode = 32
        inputSchemaJson = '{"type":"object","properties":{"invoiceNumber":{"type":"string"},"vendor":{"type":["string","null"]},"vendorCode":{"type":["string","null"]},"poNumber":{"type":["string","null"]},"amount":{"type":["number","string"]},"lines":{}},"required":["invoiceNumber","amount"]}'
        outputSchemaJson = '{"type":"object","properties":{"decision":{"type":"string","enum":["pay","review"]},"reason":{"type":"string","maxLength":300}},"required":["decision","reason"]}'
        capabilities = @(); delegateVersionIds = $pins
    }
    if ($null -eq $lead) {
        $lead = Initialize-Agent -Name 'Invoice review lead' -Description 'Decides pay or review by asking the PO matcher and the Vendor checker.' -Draft $leadDraft
    } elseif ($NewLeadDraft -or -not (Get-Prop $lead 'latestPublishedVersionId')) {
        Invoke-Api -Method PUT -Path "/api/v1/agents/$($lead.agentId)/draft" -Body $leadDraft | Out-Null
        $script:Done.Add("updated the lead draft with both specialists pinned")
        $lead = Find-Agent 'Invoice review lead'
    } else { $script:Done.Add("reused published agent 'Invoice review lead'") }

    $leadVersion = Get-Prop $lead 'latestPublishedVersionId'
    if ($NewLeadDraft) { $script:Manual.Add("PUBLISH the new draft of 'Invoice review lead' as $PublisherHint, then run this script again with -SaveNewDraft and promote the new workflow version.") }
    if (-not $leadVersion) {
        $leadVersion = Get-Prop $lead 'draftVersionId'
        $script:Manual.Add("PUBLISH 'Invoice review lead' as $PublisherHint, then run this script again with -SaveNewDraft so the workflow pins the published lead.")
    }

    # Step 3: queues (input with a Queue trigger; ready-to-pay target).
    $queues = @(Get-Items (Invoke-Api -Method GET -Path "/api/v1/queues?projectId=$ProjectId") | Where-Object { "$(Get-Prop $_ 'projectId')" -eq "$ProjectId" })
    $ready = @($queues | Where-Object { $_.name -eq $ReadyQueueName }) | Select-Object -First 1
    if ($null -eq $ready) { $q = Invoke-Api -Method POST -Path '/api/v1/queues' -Body @{ name = $ReadyQueueName; maxRetries = 0; projectId = "$ProjectId" }; $ready = [pscustomobject]@{ queueId = $q.queueId }; $script:Done.Add("created queue '$ReadyQueueName'") }
    $inputQueue = @($queues | Where-Object { $_.name -eq $InputQueueName }) | Select-Object -First 1
    if ($null -eq $inputQueue) { $q = Invoke-Api -Method POST -Path '/api/v1/queues' -Body @{ name = $InputQueueName; maxRetries = 0; projectId = "$ProjectId" }; $inputQueue = [pscustomobject]@{ queueId = $q.queueId }; $script:Done.Add("created queue '$InputQueueName'") }

    # Step 4: the workflow and one draft version.
    $wf = @(Get-Items (Invoke-Api -Method GET -Path '/api/v1/workflows') | Where-Object { $_.name -eq $WorkflowName -and "$(Get-Prop $_ 'projectId')" -eq "$ProjectId" }) | Select-Object -First 1
    if ($null -eq $wf) {
        $w = Invoke-Api -Method POST -Path '/api/v1/workflows' -Body @{ name = $WorkflowName; description = 'A lead agent asks two specialist agents, then pays or sends the invoice for review.'; projectId = "$ProjectId"; createdBy = "$UserId" }
        $workflowId = "$($w.workflowId)"; $script:Done.Add("created workflow '$WorkflowName'")
    } else { $workflowId = "$($wf.workflowId)" }
    $versions = @(Get-Items (Invoke-Api -Method GET -Path "/api/v1/workflows/$workflowId/versions"))
    if ($versions.Count -gt 0 -and -not $SaveNewDraft) {
        $versionId = "$(($versions | Select-Object -First 1).versionId)"
        $script:Done.Add("workflow already has a version; kept it (use -SaveNewDraft to replace)")
    } else {
        $bindings = '{"invoiceNumber":"{{input.payload.invoiceNumber}}","vendor":{"$optional":"{{input.payload.vendor}}"},"vendorCode":{"$optional":"{{input.payload.vendorCode}}"},"poNumber":{"$optional":"{{input.payload.poNumber}}"},"amount":"{{input.payload.amount}}","lines":{"$optional":"{{input.payload.lines}}"}}'
        $nodes = @(
            @{ nodeId = 'lead'; nodeType = 'agent.invoke'; displayName = 'Invoice review lead'; properties = @{ AgentId = "$($lead.agentId)"; AgentVersionId = "$leadVersion"; InputBindings = $bindings } },
            @{ nodeId = 'decide'; nodeType = 'decision'; displayName = 'Pay?'; properties = @{ Field = '{{nodes.lead.output.result.decision}}'; Operator = 'Equals'; ExpectedValue = 'pay' } },
            @{ nodeId = 'queue'; nodeType = 'queue.add_item'; displayName = 'Add to queue: ready to pay'; properties = @{ QueueId = "$($ready.queueId)"; Mode = 'single'; Content = '{"invoice":"{{input.payload.invoiceNumber}}","vendor":"{{input.payload.vendor}}","amount":"{{input.payload.amount}}","reason":"{{nodes.lead.output.result.reason}}"}'; Reference = '{{input.payload.invoiceNumber}}'; OnDuplicate = 'skip' } },
            @{ nodeId = 'approve'; nodeType = 'approval.human'; displayName = 'Review the invoice'; properties = @{ AssigneeRule = 'role:Approver'; SlaWindowMinutes = '1440' } },
            @{ nodeId = 'end-paid'; nodeType = 'terminal'; displayName = 'Done (ready to pay)'; properties = @{ Outcome = 'Succeeded' } },
            @{ nodeId = 'end-reviewed'; nodeType = 'terminal'; displayName = 'Done (reviewed)'; properties = @{ Outcome = 'Succeeded' } },
            @{ nodeId = 'end-failed'; nodeType = 'terminal'; displayName = 'Lead failed'; properties = @{ Outcome = 'Failed'; ReasonCode = 'LEAD_FAILED'; ErrorMessage = 'The lead agent could not decide.' } }
        )
        $edges = @(
            @{ edgeId = 'e1'; fromNodeId = 'lead'; toNodeId = 'decide'; conditionType = 'OnSuccess' },
            @{ edgeId = 'e1x'; fromNodeId = 'lead'; toNodeId = 'end-failed'; conditionType = 'OnFailure' },
            @{ edgeId = 'e2'; fromNodeId = 'decide'; toNodeId = 'queue'; conditionType = 'OnSuccess' },
            @{ edgeId = 'e3'; fromNodeId = 'decide'; toNodeId = 'approve'; conditionType = 'OnFailure' },
            @{ edgeId = 'e4'; fromNodeId = 'queue'; toNodeId = 'end-paid'; conditionType = 'Always' },
            @{ edgeId = 'e5'; fromNodeId = 'approve'; toNodeId = 'end-reviewed'; conditionType = 'Always' }
        )
        $saved = Invoke-Api -Method POST -Path "/api/v1/workflows/$workflowId/versions/draft" -Body @{ authorId = "$UserId"; startNodeId = 'lead'; nodes = $nodes; edges = $edges }
        $versionId = "$($saved.workflowVersionId)"; $script:Done.Add("saved workflow draft version $versionId")
    }

    # Step 5: the Queue trigger on the input queue.
    $triggers = @(Get-Items (Invoke-Api -Method GET -Path "/api/v1/workflows/$workflowId/triggers"))
    if (-not (@($triggers | Where-Object { "$(Get-Prop $_ 'triggerType')" -eq 'Queue' -and "$(Get-Prop $_ 'queueId')" -eq "$($inputQueue.queueId)" }))) {
        Invoke-Api -Method POST -Path "/api/v1/workflows/$workflowId/triggers" -Body @{ type = 'Queue'; queueId = "$($inputQueue.queueId)"; maxConcurrency = 1 } | Out-Null
        $script:Done.Add("added a Queue trigger on '$InputQueueName'")
    }

    # Step 6 (optional): feed invoices from the source queue.
    if ($FeedInvoices -gt 0) {
        $source = @($queues | Where-Object { $_.name -eq $SourceQueueName }) | Select-Object -First 1
        if ($null -eq $source) { throw "No queue named '$SourceQueueName' to copy invoices from." }
        $fed = 0; $suffix = (Get-Date).ToString('HHmmss')
        foreach ($item in (Get-Items (Invoke-Api -Method GET -Path "/api/v1/queues/$($source.queueId)/items?page=0&pageSize=$([Math]::Min(200, $FeedInvoices * 4))"))) {
            if ($fed -ge $FeedInvoices) { break }
            # The list answer has no item content; the item's own route does.
            $detail = Invoke-Api -Method GET -Path "/api/v1/queues/$($source.queueId)/items/$($item.itemId)"
            $content = $null
            foreach ($n in @('content', 'specificContent', 'specificContentJson')) { if (-not $content) { $content = Get-Prop $detail $n } }
            if (-not $content) { continue }
            if ($content -isnot [string]) { $content = $content | ConvertTo-Json -Depth 20 -Compress }
            if ($content -notmatch '"invoiceNumber"') { continue }
            $ref = "$(Get-Prop $item 'reference')"; if (-not $ref) { $ref = "item-$fed" }
            Invoke-Api -Method POST -Path "/api/v1/queues/$($inputQueue.queueId)/items" -Body @{ specificContentJson = $content; reference = "$ref-$suffix"; priority = 0 } | Out-Null
            $fed++
        }
        $script:Done.Add("fed $fed invoice item(s) into '$InputQueueName'")
    }

    Write-Step "Validating version $versionId"
    $check = Invoke-Api -Method GET -Path "/api/v1/workflows/$workflowId/versions/$versionId/promotion-check"
    Write-Host ($check | ConvertTo-Json -Depth 8)
    $script:Manual.Add("PROMOTE '$WorkflowName' (version $versionId) as $PublisherHint, then feed invoices: rerun with -FeedInvoices 3, or add items to '$InputQueueName' in Runs > Queues.")
}

Write-Host ''
Write-Host '== Done ==' -ForegroundColor Green
$script:Done | ForEach-Object { Write-Host "  $_" }
Write-Host '== Next (manual) ==' -ForegroundColor Yellow
$script:Manual | ForEach-Object { Write-Host "  - $_" }
