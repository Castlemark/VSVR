<#
.SYNOPSIS
Runs an isolated renderer capture against a copied world or the original main-menu Options host.
.DESCRIPTION
Validates scenario input before creating a fresh run. World mode uses SQLite backup of the named save; menu-only mode skips save copying. Copies client settings/mods into isolated data, verifies six muted audio settings, launches only its own dotnet client child with the staged startup hook, records stdout/stderr, and verifies result artifacts. Default window mode stays hidden; Visible/KeepOpen require explicit selection. Timeout terminates only this child. PreflightOnly validates scenario/path/input-profile preparation without creating a run or launching a child.
.PARAMETER PackageDirectory
Complete staged runtime root supplying the startup hook and ordinary mod directories.
.PARAMETER OutputDirectory
Fresh run directory; existing runs are rejected and never merged or deleted.
.PARAMETER GameDirectory
Official client installation used for runtimeconfig/deps/game assemblies; defaults to APPDATA/Vintagestory.
.PARAMETER SourceDataDirectory
User data root supplying clientsettings.json and the named save; defaults to APPDATA/VintagestoryData.
.PARAMETER UseNormalProfileForStockMenuProof
Opt in to a hidden stock-menu stereo probe using the normal profile in place. Requires an explicit main-context scenario. The harness does not inspect audio settings or copy, edit or clean up the profile; the game can still write to it during normal operation.
.PARAMETER StockMenuHandoffFixture
Offline disposable .vcdbs fixture. The harness copies it into the run directory and loads that copy only after the hidden normal-profile menu scenario passes.
.PARAMETER StockMenuCloudFixture
Prepared offline clientsettings.json for the hidden stereo-menu-clouds scenario. Copied into the new run's profile without audio processing.
.PARAMETER World
Existing save basename without .vcdbs or directory components; defaults to foggy village story.
.PARAMETER Commands
Optional command file forwarded to the child after resolving its path.
.PARAMETER Frames
Optional explicit frame list forwarded to the child; unique nonnegative parsed entries determine the verifier's expected count.
.PARAMETER Count
Requested ordinary capture count when no explicit Frames list is supplied.
.PARAMETER Stride
Requested interval between ordinary captures, forwarded to the child.
.PARAMETER First
First requested ordinary capture frame and default parity-capture frame.
.PARAMETER GodRayCoverageFrame
Hidden simulated stereo only: selected device frame for the native god-ray coverage probe, or 0 to disable.
.PARAMETER CommandFrame
Frame boundary at which the child runs the supplied commands.
.PARAMETER FixedDt
Fixed frame timestep in seconds forwarded to the child, constrained to zero through one.
.PARAMETER TimeoutSeconds
Child timeout in seconds; the launcher checks at 30-second intervals and kills its own child after the additional grace. NativeCrashCapture allows at most ten further seconds for a timeout snapshot.
.PARAMETER Upscaler
Initial isolated upscaler token: off, dlss, fsr3, fsr4, or xess.
.PARAMETER FrameGeneration
Initial isolated frame-generation token: off, dlss, fsr3, or xess.
.PARAMETER Scenario
Optional schema-one scenario JSON, validated then copied verbatim with its SHA256/identity into the run. Context defaults to world; main selects a menu-only lifecycle without copying or opening a save.
.PARAMETER ControllerEnabled
Currently rejected because the deferred child-owned controller input profile is required.
.PARAMETER TouchEnabled
Currently rejected because the deferred child-owned touch input profile is required.
.PARAMETER CompanionMode
Copies the input companion into isolated Mods when present; absent omits it.
.PARAMETER AdditionalModDirectory
Copies additional mod entries into the isolated run, rejecting names already supplied by the source data.
.PARAMETER NativeCrashCapture
Attaches the native crash monitor only to this launcher's client child. First-chance AV capture is armed by the runtime's shutdown marker under native-crash; normal terminal capture remains active throughout and does not swallow exceptions. At watchdog timeout, requests one thread/stack snapshot and waits at most ten seconds before terminating this child.
.PARAMETER NativeCrashMonitorPath
Optional explicit crash-monitor executable. Requires NativeCrashCapture; otherwise uses the staged package's native/win-x64/VulkanStory.CrashMonitor.exe.
.PARAMETER NativeCrashFirstChanceAv
Requires NativeCrashCapture. Arms the monitor's existing bounded first-chance access-violation capture before startup instead of waiting for shutdown.
.PARAMETER PreflightOnly
Returns compact JSON and exit 0/1 for preparation validation without creating a run directory or starting the client.
.PARAMETER ParityDump
Requests attachment dumps beneath the run's attachments directory; cannot combine with MainMenuOptions.
.PARAMETER ParityFrame
Explicit attachment-capture frame; a negative value uses First.
.PARAMETER AoOutputs
Enables the child's diagnostic AO output environment flag.
.PARAMETER AsyncPipelines
Enables asynchronous pipelines in the isolated child via its environment flag.
.PARAMETER Stereo
Runs the two-eye render path against a simulated XR runtime without a headset; cannot combine with MainMenuOptions.
.PARAMETER StereoEyeSize
Optional simulated eye dimensions as WxH, with both dimensions in 128..8192. Empty uses the renderer default.
.PARAMETER Visible
Allows the diagnostic child window to be visible and changes verifier visibility expectations.
.PARAMETER Focus
Requires Visible and Scenario. Requests focus once, then waits for confirmed focus before starting scenario ticks. Focus is never repeatedly reclaimed.
.PARAMETER KeepOpen
Requires Visible and disables child exit-on-capture-completion; the launcher's timeout still applies.
.PARAMETER KeepSave
Retains the isolated data/Saves, data/Backups and data/BackupSaves directories after the child stops, for save-related diagnostics.
.PARAMETER MainMenuOptions
Selects menu-only Options capture without opening/copying a world. Accepts only main-context scenarios; rejects commands, parity, and input switches.
.PARAMETER MainOptionsAction
Menu-only open/save/cancel action; Save/Cancel require the Image page.
.PARAMETER OptionsPage
Requested original Options page: Image, Generation, Effects, Device, Performance, or Status.
.PARAMETER Python
Python command used by snapshot-world.py for SQLite backup.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageDirectory,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$GameDirectory = "$env:APPDATA/Vintagestory",
    [string]$SourceDataDirectory = "$env:APPDATA/VintagestoryData",
    [switch]$UseNormalProfileForStockMenuProof,
    [string]$StockMenuHandoffFixture,
    [string]$StockMenuCloudFixture,
    [string]$World = 'foggy village story',
    [string]$Commands,
    [string]$Frames,
    [ValidateRange(1,100000)][int]$Count = 3,
    [ValidateRange(1,100000)][int]$Stride = 30,
    [ValidateRange(0,100000)][int]$First = 180,
    [ValidateRange(0,100000)][int]$CommandFrame = 30,
    [ValidateRange(0,1)][float]$FixedDt = 0.0166667,
    [ValidateRange(10,3600)][int]$TimeoutSeconds = 300,
    [ValidateSet('off','dlss','fsr3','fsr4','xess')][string]$Upscaler = 'off',
    [ValidateSet('off','dlss','fsr3','xess')][string]$FrameGeneration = 'off',
    [string]$Scenario,
    [switch]$ControllerEnabled,
    [switch]$TouchEnabled,
    [ValidateSet('present','absent')][string]$CompanionMode = 'present',
    [string]$AdditionalModDirectory,
    [switch]$NativeCrashCapture,
    [string]$NativeCrashMonitorPath,
    [switch]$NativeCrashFirstChanceAv,
    [switch]$PreflightOnly,
    [switch]$ParityDump,
    [int]$ParityFrame = -1,
    [switch]$AoOutputs,
    [switch]$AsyncPipelines,
    [switch]$Stereo,
    [ValidateRange(0,100000)][int]$GodRayCoverageFrame = 0,
    [ValidateScript({
        $_ -eq '' -or ($_ -match '^([0-9]{3,4})[xX]([0-9]{3,4})$' -and
            [int]$Matches[1] -ge 128 -and [int]$Matches[1] -le 8192 -and
            [int]$Matches[2] -ge 128 -and [int]$Matches[2] -le 8192)
    }, ErrorMessage = 'StereoEyeSize must be empty or WxH with both dimensions in 128..8192.')]
    [string]$StereoEyeSize = '',
    [switch]$Visible,
    [switch]$Focus,
    [switch]$KeepOpen,
    [switch]$KeepSave,
    [switch]$MainMenuOptions,
    [ValidateSet('open','save','cancel')][string]$MainOptionsAction = 'open',
    [ValidateSet('Image','Generation','Effects','Device','Performance','Status')][string]$OptionsPage = 'Image',
    [string]$SettingsOverrides,
    [ValidateRange(0,6)][int]$MaxWorldgenThreads = 0,
    [string]$Python = 'python'
)
$ErrorActionPreference = 'Stop'
if ($Focus -and (-not $Visible -or -not $Scenario)) { throw 'Focus requires Visible and an explicit scenario.' }
if ($GodRayCoverageFrame -gt 0 -and (-not $Stereo -or $Visible)) {
    throw 'GodRayCoverageFrame requires hidden simulated stereo.'
}
if ($KeepOpen -and -not $Visible) { throw 'KeepOpen requires the explicitly selected Visible diagnostic mode.' }
if ($MainMenuOptions -and $Stereo) { throw 'MainMenuOptions cannot combine with Stereo.' }
if ($MainMenuOptions -and ($Commands -or $ParityDump -or $ControllerEnabled -or $TouchEnabled)) {
    throw 'MainMenuOptions cannot combine with commands/parity/input profiles.'
}
if (-not $MainMenuOptions -and $MainOptionsAction -ne 'open') { throw 'MainOptionsAction requires MainMenuOptions.' }
if ($OptionsPage -ne 'Image' -and $MainOptionsAction -ne 'open') { throw 'Main Save/Cancel diagnostics require the Image page.' }

function Throw-ScenarioError([string]$Category, [string]$Message) {
    throw "H01SCENARIO|$Category|$Message"
}

<#
.SYNOPSIS
Reads a scenario object with duplicate-name rejection.
.DESCRIPTION
Returns an ordinal JsonElement dictionary backed by the caller's live document. Nonobject values use Category; duplicate fields use DuplicateProperty.
.PARAMETER Element
Live JSON object element.
.PARAMETER Category
Shape-error category.
#>
function Get-ScenarioProperties($Element, [string]$Category) {
    if ($Element.ValueKind -ne [System.Text.Json.JsonValueKind]::Object) {
        Throw-ScenarioError $Category 'Expected a JSON object.'
    }
    $properties = [System.Collections.Generic.Dictionary[string,System.Text.Json.JsonElement]]::new([StringComparer]::Ordinal)
    foreach ($property in $Element.EnumerateObject()) {
        if ($properties.ContainsKey($property.Name)) {
            Throw-ScenarioError 'DuplicateProperty' "Duplicate JSON property: $($property.Name)"
        }
        $properties.Add($property.Name, $property.Value)
    }
    return ,$properties
}

<#
.SYNOPSIS
Checks allowed and required scenario property names.
.DESCRIPTION
Uses ordinal names and throws a categorized error for unknown or missing fields without mutating the dictionary.
.PARAMETER Properties
Scenario property dictionary.
.PARAMETER Allowed
Complete accepted field-name set.
.PARAMETER Required
Names that must occur.
.PARAMETER Category
Shape-error category.
#>
function Require-ScenarioProperties($Properties, [string[]]$Allowed, [string[]]$Required, [string]$Category) {
    $allowedSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($name in $Allowed) { [void]$allowedSet.Add($name) }
    foreach ($name in $Properties.Keys) {
        if (-not $allowedSet.Contains($name)) { Throw-ScenarioError $Category "Unknown property: $name" }
    }
    foreach ($name in $Required) {
        if (-not $Properties.ContainsKey($name)) { Throw-ScenarioError $Category "Missing property: $name" }
    }
}

function Get-ScenarioString($Element, [string]$Category) {
    if ($Element.ValueKind -ne [System.Text.Json.JsonValueKind]::String) {
        Throw-ScenarioError $Category 'Expected a nonempty string.'
    }
    $value = $Element.GetString()
    if ([string]::IsNullOrEmpty($value)) { Throw-ScenarioError $Category 'Expected a nonempty string.' }
    return $value
}

function Get-ScenarioTick($Element) {
    $value = 0
    if ($Element.ValueKind -ne [System.Text.Json.JsonValueKind]::Number -or
        -not $Element.TryGetInt32([ref]$value) -or $value -lt 0 -or $value -gt 100000) {
        Throw-ScenarioError 'TickRange' 'Action ticks must be integers in 0..100000.'
    }
    return $value
}

function Get-ScenarioName($Element) {
    $value = Get-ScenarioString $Element 'CaptureName'
    if (-not [regex]::IsMatch($value, '\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z')) {
        Throw-ScenarioError 'CaptureName' 'Name must match [A-Za-z0-9][A-Za-z0-9_-]{0,63}.'
    }
    return $value
}

<#
.SYNOPSIS
Decodes one setting using its declared scalar type.
.DESCRIPTION
Accepts bool, Int32, finite Single, or string as selected by Type; wrong JSON kinds/ranges throw SettingsType. Choice normalization is separate.
.PARAMETER Name
Exact renderer setting name used in errors.
.PARAMETER Type
Declared scalar token: bool, int, float, or string.
.PARAMETER Element
Live JSON value to decode.
#>
function Get-ScenarioSettingValue([string]$Name, [string]$Type, $Element) {
    switch ($Type) {
        'bool' {
            if ($Element.ValueKind -notin @([System.Text.Json.JsonValueKind]::True,[System.Text.Json.JsonValueKind]::False)) {
                Throw-ScenarioError 'SettingsType' "RendererSettings.$Name must be Boolean."
            }
            return $Element.GetBoolean()
        }
        'int' {
            $number = 0
            if ($Element.ValueKind -ne [System.Text.Json.JsonValueKind]::Number -or
                -not $Element.TryGetInt32([ref]$number)) {
                Throw-ScenarioError 'SettingsType' "RendererSettings.$Name must be a 32-bit integer."
            }
            return $number
        }
        'float' {
            $number = [single]0
            if ($Element.ValueKind -ne [System.Text.Json.JsonValueKind]::Number -or
                -not $Element.TryGetSingle([ref]$number) -or -not [single]::IsFinite($number)) {
                Throw-ScenarioError 'SettingsType' "RendererSettings.$Name must be a finite number."
            }
            return $number
        }
        'string' {
            if ($Element.ValueKind -ne [System.Text.Json.JsonValueKind]::String) {
                Throw-ScenarioError 'SettingsType' "RendererSettings.$Name must be a string."
            }
            return $Element.GetString()
        }
    }
    Throw-ScenarioError 'SettingsType' "Unsupported RendererSettings type for $Name."
}

function Normalize-ScenarioChoice([string]$Value, [string[]]$Choices, [string]$Name) {
    foreach ($choice in $Choices) {
        if ([string]::Equals($Value.Trim(), $choice, [StringComparison]::OrdinalIgnoreCase)) { return $choice }
    }
    Throw-ScenarioError 'SettingsEnum' ("Unknown choice for RendererSettings." + $Name + ": " + $Value)
}

<#
.SYNOPSIS
Validates a scenario settings action and advances validation choice state.
.DESCRIPTION
Rejects unknown fields, wrong scalar types, unsupported choices, and enabling deferred input. Mutates only the script-owned sequential validation state; it does not execute renderer settings.
.PARAMETER Values
Live JSON object holding setting changes.
#>
function Apply-ScenarioSettings($Values) {
    $properties = Get-ScenarioProperties $Values 'SettingsShape'
    foreach ($name in $properties.Keys) {
        if (-not $script:settingTypes.ContainsKey($name)) {
            Throw-ScenarioError 'SettingsProperty' "Unknown RendererSettings property: $name"
        }
    }
    $updates = [System.Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    foreach ($name in $properties.Keys) {
        $value = Get-ScenarioSettingValue $name $script:settingTypes[$name] $properties[$name]
        if (($name -eq 'ControllerEnabled' -or $name -eq 'TouchEnabled') -and $value) {
            Throw-ScenarioError 'InputProfileRequired' ($name + '=true requires the deferred child-owned input profile.')
        }
        $updates.Add($name, $value)
    }

    $upscalerInput = if ($updates.ContainsKey('Upscaler')) { $updates['Upscaler'] } else { $script:scenarioSettingsState['Upscaler'] }
    $upscaler = Normalize-ScenarioChoice $upscalerInput @('off','dlss','xess','fsr3','fsr4') 'Upscaler'
    $qualityInput = if ($updates.ContainsKey('UpscalerQuality')) { $updates['UpscalerQuality'] } else { $script:scenarioSettingsState['UpscalerQuality'] }
    $qualityChoices = if ($upscaler -eq 'xess') {
        @('dlaa','ultraquality','ultraqualityplus','quality','balanced','performance','ultraperformance')
    } else { @('dlaa','quality','balanced','performance','ultraperformance') }
    if ($updates.ContainsKey('UpscalerQuality')) {
        $quality = Normalize-ScenarioChoice $qualityInput $qualityChoices 'UpscalerQuality'
    }
    elseif ($qualityChoices -cnotcontains $qualityInput) { $quality = 'quality' }
    else { $quality = Normalize-ScenarioChoice $qualityInput $qualityChoices 'UpscalerQuality' }
    $frameGenerationInput = if ($updates.ContainsKey('FrameGeneration')) { $updates['FrameGeneration'] } else { $script:scenarioSettingsState['FrameGeneration'] }
    $frameGeneration = Normalize-ScenarioChoice $frameGenerationInput @('off','dlss','fsr3','xess') 'FrameGeneration'
    $latencyInput = if ($updates.ContainsKey('LowLatencyMode')) { $updates['LowLatencyMode'] } else { $script:scenarioSettingsState['LowLatencyMode'] }
    $latency = Normalize-ScenarioChoice $latencyInput @('off','on','boost') 'LowLatencyMode'
    $aoInput = if ($updates.ContainsKey('AmbientOcclusion')) { $updates['AmbientOcclusion'] } else { $script:scenarioSettingsState['AmbientOcclusion'] }
    $ao = Normalize-ScenarioChoice $aoInput @('auto','vanilla','gtao') 'AmbientOcclusion'
    $aoPresetInput = if ($updates.ContainsKey('AmbientOcclusionPreset')) { $updates['AmbientOcclusionPreset'] } else { $script:scenarioSettingsState['AmbientOcclusionPreset'] }
    $aoPreset = Normalize-ScenarioChoice $aoPresetInput @('low','medium','high','ultra') 'AmbientOcclusionPreset'
    $script:scenarioSettingsState['Upscaler'] = $upscaler
    $script:scenarioSettingsState['UpscalerQuality'] = $quality
    $script:scenarioSettingsState['FrameGeneration'] = $frameGeneration
    $script:scenarioSettingsState['LowLatencyMode'] = $latency
    $script:scenarioSettingsState['AmbientOcclusion'] = $ao
    $script:scenarioSettingsState['AmbientOcclusionPreset'] = $aoPreset
}

function Get-ScenarioNumber($Element, [string]$Category) {
    $number = 0.0
    if ($Element.ValueKind -ne [System.Text.Json.JsonValueKind]::Number -or
        -not $Element.TryGetDouble([ref]$number) -or -not [double]::IsFinite($number)) {
        Throw-ScenarioError $Category 'Expected a finite JSON number.'
    }
    return $number
}

<#
.SYNOPSIS
Checks schema-one scenario actions before run creation.
.DESCRIPTION
Validates bounded ordered actions, unique identities, capture/checkpoint names, settings/assertions, and earlier delta baselines. Advances script-owned choice validation state and returns Id/ActionCount; errors carry H01SCENARIO categories.
.PARAMETER Root
Root element retained by the caller's live JsonDocument.
#>
function Test-ScenarioDocument($Root) {
    $rootProperties = Get-ScenarioProperties $Root 'ScenarioField'
    Require-ScenarioProperties $rootProperties @('schema','id','actions','context','description') @('schema','id','actions') 'ScenarioField'
    if ($rootProperties.ContainsKey('description')) { $null = Get-ScenarioString $rootProperties['description'] 'ScenarioField' }
    $context = if ($rootProperties.ContainsKey('context')) { Get-ScenarioString $rootProperties['context'] 'ScenarioContext' } else { 'world' }
    if ($context -cnotin @('world','main')) { Throw-ScenarioError 'ScenarioContext' 'Context must be world or main.' }
    $schema = 0
    if ($rootProperties['schema'].ValueKind -ne [System.Text.Json.JsonValueKind]::Number -or
        -not $rootProperties['schema'].TryGetInt32([ref]$schema) -or $schema -ne 1) {
        Throw-ScenarioError 'SchemaVersion' 'Scenario schema must be integer 1.'
    }
    $scenarioId = Get-ScenarioString $rootProperties['id'] 'ScenarioId'
    $actions = $rootProperties['actions']
    if ($actions.ValueKind -ne [System.Text.Json.JsonValueKind]::Array -or
        $actions.GetArrayLength() -lt 1 -or $actions.GetArrayLength() -gt 128) {
        Throw-ScenarioError 'ActionsRange' 'Scenario must contain 1..128 actions.'
    }
    $ids = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $captureNames = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $checkpointIndexes = [System.Collections.Generic.Dictionary[string,int]]::new([StringComparer]::Ordinal)
    $previousTick = -1
    $previousKind = $null
    $index = 0
    foreach ($action in $actions.EnumerateArray()) {
        $properties = Get-ScenarioProperties $action 'ActionField'
        # Each action kind validates its complete property set below.
        foreach ($name in @('id','tick','kind')) {
            if (-not $properties.ContainsKey($name)) { Throw-ScenarioError 'ActionField' "Missing property: $name" }
        }
        $actionId = Get-ScenarioString $properties['id'] 'ActionId'
        if (-not $ids.Add($actionId)) { Throw-ScenarioError 'DuplicateId' "Action IDs must be unique: $actionId" }
        $tick = Get-ScenarioTick $properties['tick']
        if ($tick -lt $previousTick) { Throw-ScenarioError 'TickRange' 'Action ticks must be nondecreasing.' }
        $kind = Get-ScenarioString $properties['kind'] 'ActionKind'
        switch -CaseSensitive ($kind) {
            'world-cycle' {
                Require-ScenarioProperties $properties @('id','tick','kind') @() 'ActionField'
                if ($context -cne 'world') { Throw-ScenarioError 'ScenarioContext' 'world-cycle requires a world scenario.' }
            }
            'settings' {
                Require-ScenarioProperties $properties @('id','tick','kind','values','comment') @('values') 'ActionField'
                if ($properties.ContainsKey('comment')) { $null = Get-ScenarioString $properties['comment'] 'ActionField' }
                Apply-ScenarioSettings $properties['values']
            }
            'camera' {
                Require-ScenarioProperties $properties @('id','tick','kind','yawDeltaDegrees','mode') @('yawDeltaDegrees') 'ActionField'
                if ($properties.ContainsKey('mode')) {
                    $mode = Get-ScenarioString $properties['mode'] 'CameraMode'
                    if ($mode -cnotin @('FirstPerson','ThirdPerson','Overhead')) { Throw-ScenarioError 'CameraMode' "Unknown camera mode: $mode" }
                }
                $yaw = Get-ScenarioSettingValue 'YawDeltaDegrees' 'float' $properties['yawDeltaDegrees']
                if ($context -cne 'world' -or [Math]::Abs($yaw) -gt 180) {
                    Throw-ScenarioError 'CameraRange' 'Camera yaw requires a world and finite degrees in -180..180.'
                }
            }
            'resize' {
                Require-ScenarioProperties $properties @('id','tick','kind','width','height') @('width','height') 'ActionField'
                foreach ($dimension in @('width','height')) {
                    $size = 0
                    if ($properties[$dimension].ValueKind -ne [System.Text.Json.JsonValueKind]::Number -or
                        -not $properties[$dimension].TryGetInt32([ref]$size) -or $size -lt 128 -or $size -gt 8192) {
                        Throw-ScenarioError 'ResizeRange' 'Resize dimensions must be integers in 128..8192.'
                    }
                }
            }
            'options' {
                Require-ScenarioProperties $properties @('id','tick','kind','operation','page') @('operation') 'ActionField'
                $operation = Get-ScenarioString $properties['operation'] 'OptionsOperation'
                if ($operation -cnotin @('open','toggle-taa','save','cancel','back','resume','close','open-stock-graphics','clouds-volumetric','clouds-off')) {
                    Throw-ScenarioError 'OptionsOperation' "Unknown Options operation: $operation"
                }
                if ($operation -cin @('open-stock-graphics','clouds-volumetric','clouds-off') -and
                    ($scenarioId -cne 'stereo-menu-clouds' -or $context -cne 'main')) {
                    Throw-ScenarioError 'OptionsOperation' 'Stock cloud operations require the main stereo-menu-clouds scenario.'
                }
                if ($context -ceq 'main' -and $operation -ceq 'resume') {
                    Throw-ScenarioError 'OptionsOperation' 'Main-context scenarios cannot resume a world.'
                }
                if ($properties.ContainsKey('page')) {
                    $page = Get-ScenarioString $properties['page'] 'OptionsPage'
                    if ($operation -cne 'open' -or $page -cnotin @('Image','Generation','Effects','Device','Performance','Status')) {
                        Throw-ScenarioError 'OptionsPage' 'Page is allowed only for open and must be Image, Generation, Effects, Device, Performance or Status.'
                    }
                }
            }
            'capture' {
                Require-ScenarioProperties $properties @('id','tick','kind','name','attachments') @('name','attachments') 'ActionField'
                $name = Get-ScenarioName $properties['name']
                if (-not $captureNames.Add($name)) { Throw-ScenarioError 'CaptureName' "Capture names must be unique: $name" }
                if ($properties['attachments'].ValueKind -notin @([System.Text.Json.JsonValueKind]::True,[System.Text.Json.JsonValueKind]::False)) {
                    Throw-ScenarioError 'CaptureAttachments' 'Capture attachments must be Boolean.'
                }
            }
            'checkpoint' {
                Require-ScenarioProperties $properties @('id','tick','kind','name') @('name') 'ActionField'
                $name = Get-ScenarioName $properties['name']
                if ($checkpointIndexes.ContainsKey($name)) { Throw-ScenarioError 'CheckpointName' "Checkpoint names must be unique: $name" }
                $checkpointIndexes.Add($name, $index)
            }
            'assert' {
                Require-ScenarioProperties $properties @('id','tick','kind','field','op','expected','baseline') @('field','op','expected') 'ActionField'
                $field = Get-ScenarioString $properties['field'] 'AssertionField'
                if (-not $script:assertionKinds.ContainsKey($field)) { Throw-ScenarioError 'AssertionField' "Unknown assertion field: $field" }
                $operator = Get-ScenarioString $properties['op'] 'AssertionOperator'
                if ($operator -cnotin @('eq','gte','deltaGte')) { Throw-ScenarioError 'AssertionOperator' "Unknown assertion operator: $operator" }
                $expected = $properties['expected']
                $fieldType = $script:assertionKinds[$field]
                $nullable = $fieldType.EndsWith('?')
                $baseType = $fieldType.TrimEnd('?')
                if ($operator -eq 'eq') {
                    if ($expected.ValueKind -eq [System.Text.Json.JsonValueKind]::Null -and $nullable) { }
                    elseif ($baseType -eq 'bool' -and $expected.ValueKind -notin @([System.Text.Json.JsonValueKind]::True,[System.Text.Json.JsonValueKind]::False)) {
                        Throw-ScenarioError 'AssertionExpected' 'eq expected value must be Boolean.'
                    }
                    elseif ($baseType -eq 'number') { [void](Get-ScenarioNumber $expected 'AssertionExpected') }
                    elseif ($baseType -eq 'string' -and $expected.ValueKind -ne [System.Text.Json.JsonValueKind]::String) {
                        Throw-ScenarioError 'AssertionExpected' 'eq expected value must be a string.'
                    }
                    elseif ($expected.ValueKind -eq [System.Text.Json.JsonValueKind]::Null) {
                        Throw-ScenarioError 'AssertionExpected' 'Null is allowed only for nullable fields.'
                    }
                }
                else {
                    if ($baseType -ne 'number') { Throw-ScenarioError 'AssertionExpected' "$operator requires a numeric assertion field." }
                    [void](Get-ScenarioNumber $expected 'AssertionExpected')
                }
                if ($expected.ValueKind -eq [System.Text.Json.JsonValueKind]::String) {
                    $choice = $expected.GetString()
                    $choices = switch -CaseSensitive ($field) {
                        { $_ -in @('requestedUpscaler','effectiveUpscaler') } { @('off','dlss','xess','fsr3','fsr4'); break }
                        { $_ -in @('requestedFrameGeneration','effectiveFrameGeneration') } { @('off','dlss','fsr3','xess'); break }
                        'phase' { @('completedFrame'); break }
                        'optionsHost' { @('none','main','world'); break }
                        'optionsPage' { @('Image','Generation','Effects','Device','Performance','Status','Graphics','Home'); break }
                        default { $null }
                    }
                    if ($null -ne $choices -and -not ($choices -ccontains $choice)) {
                        Throw-ScenarioError 'AssertionExpected' ("Unknown assertion choice for " + $field + ": " + $choice)
                    }
                }
                if ($operator -eq 'deltaGte') {
                    if ($field -notin @('successfulUpscaleFrames','preparedFrames','realPresents','hostGeneratedPresents','sdkReportedPresents','validAnimatedHistoryUploads','animatedMotionWindows','validRigidHistoryWrites','rigidEntityMotionWindows','validRigidEntityHistoryWrites','inventoryMotionWindows','validInventoryHistoryWrites','inventorySharedGeometryDraws','quadMotionDrawsRecorded','quadMotionCompositesRecorded','quadMotionValidInstances','sceneDrawCommandsTerrain','sceneDrawCommandsEntity','sceneDrawCommandsParticle','sceneDrawCommandsCompat')) {
                        Throw-ScenarioError 'AssertionField' 'deltaGte is supported only for monotonic session totals.'
                    }
                    if (-not $properties.ContainsKey('baseline')) { Throw-ScenarioError 'AssertionBaseline' 'deltaGte requires a baseline checkpoint.' }
                    $baseline = Get-ScenarioString $properties['baseline'] 'AssertionBaseline'
                    if (-not $checkpointIndexes.ContainsKey($baseline) -or $checkpointIndexes[$baseline] -ge $index) {
                        Throw-ScenarioError 'AssertionBaseline' 'deltaGte baseline must name an earlier checkpoint.'
                    }
                }
                elseif ($properties.ContainsKey('baseline')) {
                    Throw-ScenarioError 'AssertionBaseline' 'baseline is allowed only for deltaGte.'
                }
            }
            default { Throw-ScenarioError 'ActionKind' "Unknown scenario action kind: $kind" }
        }
        if ($tick -eq $previousTick -and ($kind -ceq 'world-cycle' -or $previousKind -ceq 'world-cycle')) {
            Throw-ScenarioError 'WorldCycleTick' 'world-cycle must be the only action at its declared tick.'
        }
        $previousTick = $tick
        $previousKind = $kind
        $index++
    }
    return @{ Id = $scenarioId; ActionCount = $index; Context = $context }
}

$script:settingTypes = [System.Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
foreach ($name in @('Enabled','OpenXrFoveation','OpenXrFoveatedGodRays','Taa','TaaJitterDev','ShowFpsCounter','AmbientOcclusionDebugView','GodRaysSampleCap','HandheldShadowTier','NativeShaders','Streamline','ControllerEnabled','TouchEnabled','ShadowFarFoliage','EntityShadowCull','UploadQueueSortSkip','AnimationLinqFree','FallingBlockMeshFix','MeshPartPool','ParticleDistanceGate','DroppedItemCull','OutfitShapeCache','ChunkVisibilityWalk','TerrainOcclusionCull','EntityOcclusionCull','ParallelChunkReads')) {
    $script:settingTypes.Add($name, 'bool')
}
foreach ($name in @('RenderScale','TaaSharpness','TaaMipBias','UpscalerLodBiasOffset')) { $script:settingTypes.Add($name, 'float') }
foreach ($name in @('TaaDebugView','FrameGenerationMultiplier','EntityShadowDistance','DroppedItemDistance')) { $script:settingTypes.Add($name, 'int') }
foreach ($name in @('Upscaler','UpscalerQuality','FrameGeneration','LowLatencyMode','AmbientOcclusion','AmbientOcclusionPreset','WorldgenWorkers')) {
    $script:settingTypes.Add($name, 'string')
}
$script:assertionKinds = [System.Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
foreach ($name in @('quadMotionDrawsRecorded','quadMotionCompositesRecorded','quadMotionValidInstances','sceneDrawCommandsTerrain','sceneDrawCommandsEntity','sceneDrawCommandsParticle','sceneDrawCommandsCompat')) { $script:assertionKinds.Add($name, 'number') }
foreach ($name in @('hidden','focused','stagedModLoaded','worldReady','hasCurrentWorldSample','inputsPreparedThisFrame','cpuRenderCycleSucceeded','presentCallReturned','pauseMenuOpen','requestedTaa','appliedTaa','persistedTaa','upscaleEvaluatedThisFrame','taaResolvedThisFrame','godRaysInScene','mapPageRendererActive','managedDependencyResolutionVerified')) {
    $script:assertionKinds.Add($name, 'bool')
}
foreach ($name in @('WorldCaptured','MotionValid','HasCamera','temporalReset','worldPaused')) { $script:assertionKinds.Add($name, 'bool?') }
foreach ($name in @('temporalFrameId','renderWidth','renderHeight','configuredDlssGeneratedFrames','dlssStateQueryFrameId','dlssStateQueryResult','dlssMaximumGenerated','dlssDynamicMfgSupport','successfulUpscaleFrames','preparedFrames')) {
    $script:assertionKinds.Add($name, 'number?')
}
foreach ($name in @('displayWidth','displayHeight','realPresents','hostGeneratedPresents','sdkReportedPresents','sdkReportedDlssPresents','scenarioTick','worldFrame','sampledAtFrameId','completedFrameId','windowWidth','windowHeight','validAnimatedHistoryUploads','animatedMotionWindows','validRigidHistoryWrites','rigidEntityMotionWindows','validRigidEntityHistoryWrites','inventoryMotionWindows','validInventoryHistoryWrites','inventorySharedGeometryDraws')) {
    $script:assertionKinds.Add($name, 'number')
}
foreach ($name in @('requestedUpscaler','effectiveUpscaler','requestedFrameGeneration','effectiveFrameGeneration','preparationStatus','sessionId','phase','optionsHost')) {
    $script:assertionKinds.Add($name, 'string')
}
$script:assertionKinds.Add('optionsPage', 'string?')
$script:scenarioSettingsState = @{
    Upscaler = $Upscaler
    UpscalerQuality = 'quality'
    FrameGeneration = $FrameGeneration
    LowLatencyMode = 'on'
    AmbientOcclusion = 'auto'
    AmbientOcclusionPreset = 'medium'
}

$scenarioSourcePath = $null
$scenarioSourceBytes = $null
$scenarioId = $null
$scenarioInputHash = $null
$scenarioContext = 'world'
$menuOnly = [bool]$MainMenuOptions
$runRoot = $null
$nativeCrashMonitor = $null
try {
    $runRoot = [IO.Path]::GetFullPath($OutputDirectory)
    if (Test-Path -LiteralPath $runRoot) { Throw-ScenarioError 'OutputDirectory' 'Use a fresh output directory; captures never merge or delete runs.' }
    if ($Scenario) {
        $scenarioSourcePath = [IO.Path]::GetFullPath($Scenario)
        if (-not (Test-Path -LiteralPath $scenarioSourcePath -PathType Leaf)) {
            Throw-ScenarioError 'ScenarioPath' 'Scenario file does not exist.'
        }
        $jsonOptions = [System.Text.Json.JsonDocumentOptions]::new()
        $jsonOptions.MaxDepth = 32
        $scenarioSourceBytes = [IO.File]::ReadAllBytes($scenarioSourcePath)
        $scenarioStream = [IO.MemoryStream]::new($scenarioSourceBytes)
        try { $scenarioDocument = [System.Text.Json.JsonDocument]::Parse($scenarioStream, $jsonOptions) }
        catch { Throw-ScenarioError 'MalformedJson' $_.Exception.Message }
        finally { $scenarioStream.Dispose() }
        try { $scenarioMetadata = Test-ScenarioDocument $scenarioDocument.RootElement }
        finally { $scenarioDocument.Dispose() }
        $scenarioId = $scenarioMetadata.Id
        $scenarioContext = $scenarioMetadata.Context
        if ($MainMenuOptions -and $scenarioContext -cne 'main') {
            Throw-ScenarioError 'ScenarioContext' 'MainMenuOptions requires a main-context scenario.'
        }
        $menuOnly = $menuOnly -or $scenarioContext -ceq 'main'
        if ($MainOptionsAction -ne 'open') { Throw-ScenarioError 'ScenarioContext' 'A scenario owns its Options actions; MainOptionsAction must remain open.' }
        if ($menuOnly -and ($Commands -or $ParityDump -or $ControllerEnabled -or $TouchEnabled)) {
            Throw-ScenarioError 'ScenarioContext' 'Main-context scenarios cannot combine with world commands/parity/input profiles.'
        }
        $sha = [Security.Cryptography.SHA256]::Create()
        try { $scenarioInputHash = [Convert]::ToHexString($sha.ComputeHash($scenarioSourceBytes)).ToLowerInvariant() }
        finally { $sha.Dispose() }
    }
    if ($scenarioId -ceq 'stereo-menu-presentation') {
        $presentationScenario = Join-Path $PSScriptRoot 'scenarios/stereo-menu-presentation.json'
        if (-not $UseNormalProfileForStockMenuProof -or -not $Stereo -or $StereoEyeSize -ine '960x960' -or
            $Visible -or $StockMenuHandoffFixture -or $env:VULKANSTORY_HEADLESS_MENU_TRIGGER -eq '1' -or
            $env:VULKANSTORY_HEADLESS_MENU_POINTER -ne '1' -or
            $scenarioInputHash -ine (Get-FileHash -LiteralPath $presentationScenario).Hash) {
            Throw-ScenarioError 'MenuPresentation' 'Use the checked-in capture-only scenario with normal-profile hidden 960x960 stereo and simulated pointer, without a trigger or handoff fixture.'
        }
    }
    if ($StockMenuCloudFixture -or $scenarioId -ceq 'stereo-menu-clouds') {
        if (-not $StockMenuCloudFixture -or $scenarioId -cne 'stereo-menu-clouds' -or $scenarioContext -cne 'main' -or
            -not $Stereo -or $StereoEyeSize -ine '960x960' -or $Visible -or $UseNormalProfileForStockMenuProof -or
            $StockMenuHandoffFixture -or $MainMenuOptions) {
            Throw-ScenarioError 'StockMenuCloudFixture' 'The cloud scenario requires a prepared fixture and hidden 960x960 main-context simulated stereo.'
        }
        foreach ($parameter in 'SourceDataDirectory','World','AdditionalModDirectory','SettingsOverrides','MaxWorldgenThreads','CompanionMode') {
            if ($PSBoundParameters.ContainsKey($parameter)) {
                Throw-ScenarioError 'StockMenuCloudFixture' "The cloud scenario does not accept -$parameter."
            }
        }
        if (-not (Test-Path -LiteralPath $StockMenuCloudFixture -PathType Leaf)) {
            Throw-ScenarioError 'StockMenuCloudFixture' 'The prepared clientsettings file is missing.'
        }
    }
    if ($UseNormalProfileForStockMenuProof) {
        if (-not $Scenario -or $scenarioContext -cne 'main' -or -not $Stereo -or $Visible) {
            Throw-ScenarioError 'NormalProfile' 'Normal-profile proof requires an explicit main scenario and hidden simulated stereo.'
        }
        foreach ($parameter in 'SourceDataDirectory','World','AdditionalModDirectory','SettingsOverrides','MaxWorldgenThreads','CompanionMode') {
            if ($PSBoundParameters.ContainsKey($parameter)) {
                Throw-ScenarioError 'NormalProfile' "Normal-profile proof does not accept -$parameter."
            }
        }
        if ($StockMenuHandoffFixture -and -not $UseNormalProfileForStockMenuProof) {
            Throw-ScenarioError 'NormalProfile' 'StockMenuHandoffFixture requires the explicit normal-profile proof mode.'
        }
        $profilePrefix = [IO.Path]::GetFullPath($SourceDataDirectory).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
        $outputPrefix = $runRoot.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
        if ($outputPrefix.StartsWith($profilePrefix,[StringComparison]::OrdinalIgnoreCase)) {
            Throw-ScenarioError 'NormalProfile' 'The output directory must be outside the normal profile.'
        }
    }
    if ($ControllerEnabled) { Throw-ScenarioError 'InputProfileRequired' '-ControllerEnabled requires the deferred child-owned input profile.' }
    if ($TouchEnabled) { Throw-ScenarioError 'InputProfileRequired' '-TouchEnabled requires the deferred child-owned input profile.' }
    if ($NativeCrashMonitorPath -and -not $NativeCrashCapture) {
        Throw-ScenarioError 'NativeCrashCapture' 'NativeCrashMonitorPath requires NativeCrashCapture.'
    }
    if ($NativeCrashFirstChanceAv -and -not $NativeCrashCapture) {
        Throw-ScenarioError 'NativeCrashCapture' 'NativeCrashFirstChanceAv requires NativeCrashCapture.'
    }
    if ($NativeCrashCapture) {
        $nativeCrashMonitor = [IO.Path]::GetFullPath($(if ($NativeCrashMonitorPath) { $NativeCrashMonitorPath }
            else { Join-Path $PackageDirectory 'VulkanStory/native/win-x64/VulkanStory.CrashMonitor.exe' }))
        if (-not (Test-Path -LiteralPath $nativeCrashMonitor -PathType Leaf)) {
            Throw-ScenarioError 'NativeCrashCapture' "Crash-monitor executable is missing: $nativeCrashMonitor"
        }
    }
    if ($PreflightOnly) {
        [ordered]@{ pass=$true; errorCategory=$null; error=$null; scenarioId=$scenarioId; inputSha256=$scenarioInputHash;
            childStarted=$false; childPid=$null; runDirectoryCreated=$false } | ConvertTo-Json -Compress
        exit 0
    }
}
catch {
    if (-not $PreflightOnly) { throw }
    $message = $_.Exception.Message
    $category = 'Path'
    $detail = $message
    if ($message -match '^H01SCENARIO\|([^|]+)\|(.*)$') { $category = $Matches[1]; $detail = $Matches[2] }
    [ordered]@{ pass=$false; errorCategory=$category; error=$detail; scenarioId=$scenarioId; inputSha256=$scenarioInputHash;
        childStarted=$false; childPid=$null; runDirectoryCreated=$false } | ConvertTo-Json -Compress
    exit 1
}

$gameRoot = (Resolve-Path -LiteralPath $GameDirectory).Path
$packageRoot = (Resolve-Path -LiteralPath $PackageDirectory).Path
$sourceRoot = if (-not $StockMenuCloudFixture) { (Resolve-Path -LiteralPath $SourceDataDirectory).Path }
$additionalMods = if ($AdditionalModDirectory) { (Resolve-Path -LiteralPath $AdditionalModDirectory).Path } else { $null }
if ([IO.Path]::GetFileName($World) -ne $World -or $World.EndsWith('.vcdbs')) { throw 'World must be a save basename, without extension.' }
if (-not $menuOnly) {
    $database = Join-Path $sourceRoot "Saves/$World.vcdbs"
    if (-not (Test-Path -LiteralPath $database)) { throw 'Existing user world is missing; refusing to create a replacement world.' }
}
$hook = Join-Path $packageRoot 'VulkanStory/managed/VulkanStory.Bootstrap.dll'
if (-not (Test-Path -LiteralPath $hook)) { throw 'Supply a complete staged runtime package.' }
$dotnet = (Get-Command dotnet.exe -ErrorAction Stop).Source
if (-not $UseNormalProfileForStockMenuProof -and -not $StockMenuCloudFixture) { Get-Command $Python -ErrorAction Stop | Out-Null }
if ($UseNormalProfileForStockMenuProof -or $StockMenuCloudFixture) {
    $runningClient = Get-CimInstance Win32_Process -Filter "Name='Vintagestory.exe' OR Name='dotnet.exe'" |
        Where-Object { $_.Name -ieq 'Vintagestory.exe' -or $_.CommandLine -match '(?i)[\\/]Vintagestory\.dll(?:["\s]|$)' }
    if ($runningClient) { throw 'Vintage Story is already running; refusing to launch a stock-menu probe.' }
}
New-Item -ItemType Directory -Path $runRoot | Out-Null
$dataRoot = if ($UseNormalProfileForStockMenuProof) { $sourceRoot } else { Join-Path $runRoot 'data' }
$process = $null
$ownedClientStopped = $false
# Save cleanup must also cover preparation failures and the post-exit result checks.
try {
$handoffCopy = $null
if ($StockMenuHandoffFixture) {
    $fixture = Get-Item -LiteralPath $StockMenuHandoffFixture
    $profilePrefix = $dataRoot.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    if ($fixture.PSIsContainer -or $fixture.Extension -ne '.vcdbs' -or
        $fixture.FullName.StartsWith($profilePrefix,[StringComparison]::OrdinalIgnoreCase) -or
        ($fixture.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Use an offline disposable .vcdbs outside the normal profile.'
    }
    foreach ($suffix in '-wal','-shm','-journal') {
        if (Test-Path -LiteralPath ($fixture.FullName + $suffix)) { throw 'The handoff fixture has SQLite sidecars; use a closed snapshot.' }
    }
    $handoffCopy = Join-Path $runRoot 'handoff-disposable.vcdbs'
    [IO.File]::Copy($fixture.FullName, $handoffCopy, $false)
}
if ($scenarioSourcePath) {
    $inputRoot = Join-Path $runRoot 'input'
    New-Item -ItemType Directory -Path $inputRoot | Out-Null
    $copiedScenarioPath = Join-Path $inputRoot 'scenario.json'
    [IO.File]::WriteAllBytes($copiedScenarioPath, $scenarioSourceBytes)
    $copiedScenarioHash = (Get-FileHash -LiteralPath $copiedScenarioPath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($copiedScenarioHash -ne $scenarioInputHash) { throw 'Scenario copy hash differs from the validated input.' }
    [ordered]@{ id=$scenarioId; path='input/scenario.json'; sha256=$scenarioInputHash } |
        ConvertTo-Json -Compress | Set-Content -LiteralPath (Join-Path $inputRoot 'scenario-input.json')
}
if ($StockMenuCloudFixture) {
    New-Item -ItemType Directory -Path $dataRoot | Out-Null
    Copy-Item -LiteralPath $StockMenuCloudFixture -Destination (Join-Path $dataRoot 'clientsettings.json')
}
elseif (-not $UseNormalProfileForStockMenuProof) {
New-Item -ItemType Directory -Path (Join-Path $dataRoot 'ModConfig') -Force | Out-Null
if (-not $menuOnly) {
    & $Python (Join-Path $PSScriptRoot 'snapshot-world.py') $database (Join-Path $dataRoot "Saves/$World.vcdbs")
    if ($LASTEXITCODE -ne 0) { throw 'Consistent world snapshot failed; no client launched.' }
}
foreach ($file in @('clientsettings.json')) {
    $source = Join-Path $sourceRoot $file
    if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination $dataRoot }
}
# The game's own multi-threaded worldgen (vanilla reference for worldgen parity checks).
if ($MaxWorldgenThreads -gt 0) {
    $magicSource = Join-Path $sourceRoot 'servermagicnumbers.json'
    if (-not (Test-Path -LiteralPath $magicSource)) { throw 'MaxWorldgenThreads needs the source servermagicnumbers.json; no client launched.' }
    $magic = Get-Content -LiteralPath $magicSource -Raw | ConvertFrom-Json -AsHashtable
    $magic['MaxWorldgenThreads'] = $MaxWorldgenThreads
    $magic | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $dataRoot 'servermagicnumbers.json')
}
$clientPath = Join-Path $dataRoot 'clientsettings.json'
$silentAudioKeys = @('masterSoundLevel','soundLevel','entitySoundLevel','ambientSoundLevel','weatherSoundLevel','musicLevel')
if (-not (Test-Path -LiteralPath $clientPath)) {
    @{ intSettings = @{} } | ConvertTo-Json | Set-Content -LiteralPath $clientPath
}
if (Test-Path -LiteralPath $clientPath) {
    $client = Get-Content -LiteralPath $clientPath -Raw | ConvertFrom-Json -AsHashtable
    <#
    .SYNOPSIS
    Adjusts copied client settings for the diagnostic child.
    .DESCRIPTION
    Recursively mutates dictionaries to mute audio, disable VSync/fullscreen/focus-pausing, and enable the two VulkanStory mods while preserving other disabled choices. Uses the enclosing silentAudioKeys.
    .PARAMETER node
    Copied settings node; nondictionary values are ignored.
    #>
    function Set-IsolatedSettings($node) {
        if ($node -isnot [System.Collections.IDictionary]) { return }
        foreach ($key in @($node.Keys)) {
            if ($key -in $silentAudioKeys -or $key -eq 'vsyncMode') { $node[$key] = 0 }
            elseif ($key -eq 'pauseGameOnLostFocus') { $node[$key] = $false }
            elseif ($key -eq 'fullScreen') { $node[$key] = $false }
            elseif ($key -eq 'modPaths') { $node[$key] = @('Mods', (Join-Path $dataRoot 'Mods')) }
            elseif ($key -eq 'disabledMods') {
                # Only this isolated renderer run enables its own two mods.
                # Preserve the user's disabled choices for every other mod.
                $node[$key] = @($node[$key] | Where-Object {
                    $_ -notin @('vulkanstory','vulkanstoryinput') -and
                    $_ -notmatch '^vulkanstory(?:input)?@'
                })
            }
            else { Set-IsolatedSettings $node[$key] }
        }
    }
    Set-IsolatedSettings $client
    if ($client['intSettings'] -isnot [System.Collections.IDictionary]) { $client['intSettings'] = @{} }
    foreach ($key in $silentAudioKeys) { $client['intSettings'][$key] = 0 }
    $client | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $clientPath
}
$mutedSettings = Get-Content -LiteralPath $clientPath -Raw | ConvertFrom-Json -AsHashtable
foreach ($key in $silentAudioKeys) {
    if (-not $mutedSettings['intSettings'].Contains($key) -or $mutedSettings['intSettings'][$key] -ne 0) {
        throw ('Isolated audio mute failed: ' + $key + '; no client launched.')
    }
}
@{ silent = $true; settings = 'data/clientsettings.json'; mutedKeys = $silentAudioKeys } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $runRoot 'audio-mute.json')
# Mod discovery remains the game's own loader. Private runtime is loaded from
# this package, so an installed older ordinary mod must not shadow this copy.
New-Item -ItemType Directory -Path (Join-Path $dataRoot 'Mods') -Force | Out-Null
# Isolate the complete user mod set and its configuration, not just the runtime.
$sourceMods = Join-Path $sourceRoot 'Mods'
if (Test-Path -LiteralPath $sourceMods) {
    foreach ($mod in Get-ChildItem -LiteralPath $sourceMods) {
        if ($mod.Name -in @('vulkanstory', 'vulkanstoryinput')) { continue }
        Copy-Item -LiteralPath $mod.FullName -Destination (Join-Path $dataRoot 'Mods') -Recurse
    }
}
$sourceConfig = Join-Path $sourceRoot 'ModConfig'
if (Test-Path -LiteralPath $sourceConfig) {
    foreach ($config in Get-ChildItem -LiteralPath $sourceConfig) {
        Copy-Item -LiteralPath $config.FullName -Destination (Join-Path $dataRoot 'ModConfig') -Recurse
    }
}
if ($additionalMods) {
    foreach ($mod in Get-ChildItem -LiteralPath $additionalMods) {
        $destination = Join-Path (Join-Path $dataRoot 'Mods') $mod.Name
        if ($mod.Name -in @('vulkanstory', 'vulkanstoryinput') -or (Test-Path -LiteralPath $destination)) {
            throw "Additional mod entry already exists in the isolated run: $($mod.Name)"
        }
        Copy-Item -LiteralPath $mod.FullName -Destination $destination -Recurse
    }
}
Copy-Item -LiteralPath (Join-Path $packageRoot 'Mods/vulkanstory') -Destination (Join-Path $dataRoot 'Mods') -Recurse
if ($CompanionMode -eq 'present') {
    Copy-Item -LiteralPath (Join-Path $packageRoot 'Mods/vulkanstoryinput') -Destination (Join-Path $dataRoot 'Mods') -Recurse
}
$rendererSettings = @{ Enabled=$true; Upscaler=$Upscaler; UpscalerQuality='quality'; FrameGeneration=$FrameGeneration; ShowFpsCounter=$true; Streamline=$true; ControllerEnabled=$false; TouchEnabled=$false }
# Settings read before the world loads (for example WorldgenWorkers) cannot come from a command script.
if ($SettingsOverrides) {
    $overrides = Get-Content -LiteralPath $SettingsOverrides -Raw | ConvertFrom-Json -AsHashtable
    foreach ($key in $overrides.Keys) {
        if (-not $script:settingTypes.ContainsKey($key) -or $key -in @('Enabled','ControllerEnabled','TouchEnabled','Upscaler','FrameGeneration')) {
            throw "SettingsOverrides cannot set '$key'; no client launched."
        }
        $rendererSettings[$key] = $overrides[$key]
    }
}
$rendererSettings | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $dataRoot 'ModConfig/vulkanstory.json')
}
$modDirectory = if ($UseNormalProfileForStockMenuProof -or $StockMenuCloudFixture) { Join-Path $packageRoot 'Mods\vulkanstory' }
    else { Join-Path $dataRoot 'Mods\vulkanstory' }
$info = [Diagnostics.ProcessStartInfo]::new($dotnet)
$info.UseShellExecute = $false; $info.CreateNoWindow = $true
$info.WorkingDirectory = $gameRoot
$info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true
$launchArguments = @('exec','--runtimeconfig',(Join-Path $gameRoot 'Vintagestory.runtimeconfig.json'),
    '--depsfile',(Join-Path $gameRoot 'Vintagestory.deps.json'),(Join-Path $gameRoot 'Vintagestory.dll'),
    '--dataPath',$dataRoot)
if ($UseNormalProfileForStockMenuProof -or $StockMenuCloudFixture) { $launchArguments += @('--logPath',(Join-Path $runRoot 'game-logs')) }
else { $launchArguments += @('--addModPath',(Join-Path $dataRoot 'Mods')) }
if (-not $menuOnly) { $launchArguments += @('--openWorld',$World) }
foreach ($argument in $launchArguments) { $info.ArgumentList.Add($argument) }
$info.Environment['DOTNET_STARTUP_HOOKS'] = $hook
$info.Environment['VULKANSTORY_HEADLESS'] = '1'
$info.Environment['VULKANSTORY_HEADLESS_STEREO'] = if ($Stereo) { '1' } else { '0' }
if ($GodRayCoverageFrame -gt 0) {
    $info.Environment['VULKANSTORY_HEADLESS_GOD_RAY_COVERAGE_FRAME'] = "$GodRayCoverageFrame"
    $info.Environment['VULKANSTORY_VULKAN_GPU_TIMESTAMPS'] = '0'
} else { [void]$info.Environment.Remove('VULKANSTORY_HEADLESS_GOD_RAY_COVERAGE_FRAME') }
if ($StereoEyeSize) { $info.Environment['VULKANSTORY_HEADLESS_STEREO_SIZE'] = $StereoEyeSize }
else { [void]$info.Environment.Remove('VULKANSTORY_HEADLESS_STEREO_SIZE') }
$info.Environment['VULKANSTORY_HEADLESS_VISIBLE'] = if ($Visible) { '1' } else { '0' }
$info.Environment['VULKANSTORY_HEADLESS_REQUIRE_FOCUS'] = if ($Focus) { '1' } else { '0' }
$info.Environment['VULKANSTORY_HEADLESS_MAIN_OPTIONS'] = if ($menuOnly) { '1' } else { '0' }
$info.Environment['VULKANSTORY_HEADLESS_MAIN_ACTION'] = $MainOptionsAction
$info.Environment['VULKANSTORY_HEADLESS_OPTIONS_PAGE'] = $OptionsPage
$info.Environment['VULKANSTORY_HEADLESS_MOD_DIRECTORY'] = $modDirectory
$info.Environment['VULKANSTORY_HEADLESS_FRAMES'] = Join-Path $runRoot 'frames'
$info.Environment['VULKANSTORY_HEADLESS_EXIT_WHEN_DONE'] = if ($KeepOpen -or $handoffCopy) { '0' } else { '1' }
[void]$info.Environment.Remove('VULKANSTORY_HEADLESS_STOCK_MENU_HANDOFF_SAVE')
if ($handoffCopy) {
    $info.Environment['VULKANSTORY_HEADLESS_STOCK_MENU_HANDOFF_SAVE'] = $handoffCopy
    $info.Environment['VULKANSTORY_HEADLESS_LOADING_HANDOFF'] = '1'
}
$info.Environment['VULKANSTORY_HEADLESS_FRAME_COUNT'] = "$Count"
$info.Environment['VULKANSTORY_HEADLESS_FRAME_STRIDE'] = "$Stride"
$info.Environment['VULKANSTORY_HEADLESS_FIRST_FRAME'] = "$First"
$info.Environment['VULKANSTORY_HEADLESS_FIXED_DT'] = $FixedDt.ToString([Globalization.CultureInfo]::InvariantCulture)
$info.Environment['VULKANSTORY_HEADLESS_COMMAND_FRAME'] = "$CommandFrame"
$info.Environment['VULKANSTORY_HEADLESS_TIMEOUT'] = "$TimeoutSeconds"
$info.Environment['VULKANSTORY_HEADLESS_UPSCALER'] = $Upscaler
$info.Environment['VULKANSTORY_HEADLESS_FRAME_GENERATION'] = $FrameGeneration
if ($copiedScenarioPath) { $info.Environment['VULKANSTORY_HEADLESS_SCENARIO'] = $copiedScenarioPath }
if ($AsyncPipelines) { $info.Environment['VULKANSTORY_HEADLESS_ASYNC_PIPELINES'] = '1' }
$info.Environment['VULKANSTORY_RUNTIME_DIAGNOSTICS'] = Join-Path $runRoot 'status'
$info.Environment['VULKANSTORY_BOOTSTRAP_LOG'] = Join-Path $runRoot 'bootstrap.jsonl'
if ($Frames) { $info.Environment['VULKANSTORY_HEADLESS_FRAME_LIST'] = $Frames }
if ($Commands) { $info.Environment['VULKANSTORY_HEADLESS_COMMANDS'] = (Resolve-Path -LiteralPath $Commands).Path }
if ($ParityDump) {
    $info.Environment['VULKANSTORY_PARITY_DUMP'] = Join-Path $runRoot 'attachments'
    $info.Environment['VULKANSTORY_PARITY_FRAME'] = if ($ParityFrame -ge 0) { "$ParityFrame" } else { "$First" }
}
if ($AoOutputs) { $info.Environment['VULKANSTORY_AO_OUTPUTS'] = '1' }
$reportRoot = $null
if ($NativeCrashCapture) {
    $reportRoot = Join-Path $runRoot 'native-crash'
    New-Item -ItemType Directory -Path $reportRoot | Out-Null
    if ($NativeCrashFirstChanceAv) {
        [IO.File]::WriteAllText((Join-Path $reportRoot 'capture-first-chance-av.enabled'), 'isolated startup diagnostic')
    }
    [IO.File]::WriteAllText((Join-Path $reportRoot 'bootstrap-path.txt'), (Join-Path $runRoot 'bootstrap.jsonl'))
    [IO.File]::WriteAllText((Join-Path $reportRoot 'game-data-path.txt'), $dataRoot)
    $info.Environment['VULKANSTORY_NATIVE_CRASH_CAPTURE_DIRECTORY'] = $reportRoot
}
$monitor = $null
$monitorReady = $null
$stdout = $null
$stderr = $null
$processExitCode = $null
$timedOut = $false
try {
    $process = [Diagnostics.Process]::Start($info)
    try { $process.PriorityClass = [Diagnostics.ProcessPriorityClass]::BelowNormal } catch { Write-Warning 'Could not lower harness process priority.' }
    $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
    $profileMode = if ($UseNormalProfileForStockMenuProof) { 'normal profile' } else { 'isolated data' }
    Write-Host "Headless capture PID $($process.Id), ${profileMode}: $dataRoot"
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    if ($NativeCrashCapture) {
        $readyName = 'Local\VulkanStory.HarnessCrashReady.' + $process.Id + '.' + [Guid]::NewGuid().ToString('N')
        $monitorReady = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset, $readyName)
        $monitorInfo = [Diagnostics.ProcessStartInfo]::new($nativeCrashMonitor)
        $monitorInfo.UseShellExecute = $false
        $monitorInfo.CreateNoWindow = $true
        $monitorInfo.WorkingDirectory = Split-Path -Parent $nativeCrashMonitor
        foreach ($argument in @($process.Id.ToString(), $reportRoot, $readyName, '--capture-first-chance-av')) {
            $monitorInfo.ArgumentList.Add($argument)
        }
        $monitor = [Diagnostics.Process]::Start($monitorInfo)
        if (-not $monitorReady.WaitOne(10000)) {
            throw "Native crash monitor did not become ready within 10 seconds for owned child PID $($process.Id); inspect $reportRoot/monitor.txt."
        }
        if (-not (Test-Path -LiteralPath (Join-Path $reportRoot 'monitor-ready.txt') -PathType Leaf)) {
            throw "Native crash monitor failed to attach to owned child PID $($process.Id); inspect $reportRoot/monitor.txt."
        }
        Write-Host "Native crash monitor PID $($monitor.Id) attached to owned child PID $($process.Id)."
    }
    while (-not $process.WaitForExit(30000)) {
        Write-Host "Headless PID $($process.Id) remains running."
        if ($deadline.Elapsed.TotalSeconds -gt $TimeoutSeconds + 30) {
            $timedOut = $true
            if ($NativeCrashCapture -and $monitor -and -not $process.HasExited -and -not $monitor.HasExited) {
                try {
                    $requestPath = Join-Path $reportRoot 'capture-timeout.request'
                    $completedPath = Join-Path $reportRoot 'capture-timeout.completed'
                    [IO.File]::WriteAllText($requestPath, "PID=$($process.Id)`nMonitorPID=$($monitor.Id)`n")
                    Write-Host "Requested timeout thread snapshot for owned child PID $($process.Id)."
                    $captureWait = [Diagnostics.Stopwatch]::StartNew()
                    while ($captureWait.ElapsedMilliseconds -lt 10000 -and
                        -not $process.HasExited -and -not $monitor.HasExited -and
                        -not (Test-Path -LiteralPath $completedPath -PathType Leaf)) {
                        $remainingWait = 10000 - [int]$captureWait.ElapsedMilliseconds
                        if ($remainingWait -le 0) { break }
                        [void]$process.WaitForExit([Math]::Min(100, $remainingWait))
                    }
                    if (Test-Path -LiteralPath $completedPath -PathType Leaf) {
                        Write-Host "Timeout snapshot receipt: $completedPath"
                    } else {
                        Write-Warning "Timeout snapshot did not complete within the owned-process wait; inspect $reportRoot/monitor.txt."
                    }
                } catch { Write-Warning "Owned timeout snapshot request failed: $($_.Exception.Message)" }
            }
            if (-not $process.HasExited) {
                $process.Kill() # Only the child handle this run created, never a game-name search.
            }
            if (-not $process.WaitForExit(10000)) {
                throw 'Owned client did not stop within 10 seconds after timeout termination; cleaning up its debugger.'
            }
            break
        }
    }
    $processExitCode = $process.ExitCode
}
finally {
    # An attach/preparation exception also stops only the client this launcher created.
    # The debugger disables kill-on-exit, so dispose it after the owned client has stopped.
    $ownedClientStopped = $false
    if ($process) {
        try {
            if (-not $process.HasExited) { $process.Kill(); $ownedClientStopped = $process.WaitForExit(10000) }
            else { $ownedClientStopped = $true }
        } catch { Write-Warning "Owned client cleanup failed: $($_.Exception.Message)" }
    }
    if ($monitor) {
        try {
            if (-not $monitor.WaitForExit(10000)) {
                $monitor.Kill()
                if (-not $monitor.WaitForExit(5000)) { Write-Warning 'Owned crash monitor did not stop within cleanup timeout.' }
            }
            if ($monitor.HasExited) {
                [IO.File]::WriteAllText((Join-Path $reportRoot 'monitor-exit-code.txt'), $monitor.ExitCode.ToString())
            }
        } catch { Write-Warning "Owned crash monitor cleanup failed: $($_.Exception.Message)" }
        finally { $monitor.Dispose() }
    }
    if ($monitorReady) { $monitorReady.Dispose() }
    if ($process -and -not $ownedClientStopped) {
        try {
            # Detaching a stalled debugger allows the already terminated child to exit.
            if (-not $process.HasExited) { $process.Kill(); $ownedClientStopped = $process.WaitForExit(10000) }
            else { $ownedClientStopped = $true }
            if (-not $ownedClientStopped) { Write-Warning 'Owned client did not stop within cleanup timeout.' }
        } catch { Write-Warning "Owned client cleanup after debugger detach failed: $($_.Exception.Message)" }
    }
    try {
        if ($stdout -and $ownedClientStopped) { [IO.File]::WriteAllText((Join-Path $runRoot 'stdout.log'), $stdout.GetAwaiter().GetResult()) }
        if ($stderr -and $ownedClientStopped) { [IO.File]::WriteAllText((Join-Path $runRoot 'stderr.log'), $stderr.GetAwaiter().GetResult()) }
    } catch { Write-Warning "Owned client output capture failed: $($_.Exception.Message)" }
    if ($process) { $process.Dispose() }
}
$expectedFrameCount = $Count
if (-not [string]::IsNullOrWhiteSpace($Frames)) {
    $frameSet = [System.Collections.Generic.HashSet[long]]::new()
    foreach ($part in ($Frames.Split([char[]]@(',', ' ', ';'), [StringSplitOptions]::RemoveEmptyEntries))) {
        $frame = 0L
        if ([long]::TryParse($part.Trim(), [Globalization.NumberStyles]::Integer,
            [Globalization.CultureInfo]::InvariantCulture, [ref]$frame) -and $frame -ge 0) {
            [void]$frameSet.Add($frame)
        }
    }
    $expectedFrameCount = $frameSet.Count
}
$verifyArguments = @{
    RunDirectory = $runRoot
    ExpectedFrameCount = $expectedFrameCount
    ProcessExitCode = $processExitCode
    TimedOut = $timedOut
    Visible = [bool]$Visible
    MainMenuOptions = $menuOnly
    MainOptionsAction = $MainOptionsAction
    ExpectedGameAssembly = Join-Path $packageRoot 'VulkanStory/managed/VulkanStory.Game.dll'
}
if ($Scenario) { $verifyArguments.RequireScenario = $true }
& (Join-Path $PSScriptRoot 'verify-headless-result.ps1') @verifyArguments
if ($LASTEXITCODE -ne 0) { throw 'Headless result verification failed; inspect run artifacts.' }
if ($handoffCopy -and -not (Select-String -Quiet -SimpleMatch -LiteralPath (Join-Path $runRoot 'stdout.log') `
        -Pattern '[VulkanStory stock menu handoff] PASS: stock backdrop restored after returning to the main menu.')) {
    throw 'The stock menu handoff did not produce its verified menu-to-world-to-menu receipt.'
}
if ($GodRayCoverageFrame -gt 0) {
    $coveragePath = Join-Path $runRoot 'frames/god-ray-coverage.json'
    if (-not (Test-Path -LiteralPath $coveragePath -PathType Leaf)) {
        throw "No both-eye god-ray coverage receipt for device frame $GodRayCoverageFrame."
    }
    $coverage = Get-Content -LiteralPath $coveragePath -Raw | ConvertFrom-Json
    if ($coverage.deviceFrame -ne $GodRayCoverageFrame -or $coverage.eyes.Count -ne 2 -or
        $coverage.eyes[0].eye -ne 0 -or $coverage.eyes[1].eye -ne 1) {
        throw 'God-ray coverage receipt has the wrong frame or eyes.'
    }
}
if ($scenarioId -ceq 'stereo-menu-presentation') {
    @{
        profile = 'normal'
        handoff = $false
        blackControl = $env:VULKANSTORY_HEADLESS_NO_MEADOW -eq '1'
        inputSha256 = $scenarioInputHash
    } | ConvertTo-Json -Compress | Set-Content -LiteralPath (Join-Path $runRoot 'menu-presentation-run.json') -Encoding utf8
}
Write-Host "Captured $expectedFrameCount frames in $runRoot."
if (-not $UseNormalProfileForStockMenuProof) { Write-Host 'No installed files or user settings changed.' }
}
finally {
    if ($StockMenuCloudFixture -and (-not $process -or $ownedClientStopped)) {
        # The disposable copy can contain account data; keep captures, not the credentials.
        foreach ($name in 'clientsettings.json', 'clientsettings.bkp', 'clientsettings.tmp') {
            $settingsCopy = Join-Path $dataRoot $name
            if (Test-Path -LiteralPath $settingsCopy) {
                Remove-Item -LiteralPath $settingsCopy -Force -ErrorAction Stop
            }
        }
    }
    if (-not $UseNormalProfileForStockMenuProof -and -not $KeepSave -and (-not $process -or $ownedClientStopped)) {
        try {
            $cleanupRunRoot = [IO.Path]::GetFullPath($runRoot).TrimEnd('\','/')
            $cleanupDataRoot = [IO.Path]::GetFullPath($dataRoot).TrimEnd('\','/')
            $runPrefix = $cleanupRunRoot + [IO.Path]::DirectorySeparatorChar
            $dataPrefix = $cleanupDataRoot + [IO.Path]::DirectorySeparatorChar
            if (-not $cleanupDataRoot.StartsWith($runPrefix, [StringComparison]::OrdinalIgnoreCase) -or
                -not $cleanupDataRoot.Equals((Join-Path $cleanupRunRoot 'data'), [StringComparison]::OrdinalIgnoreCase)) {
                throw 'Refusing save cleanup outside this run''s data directory.'
            }
            foreach ($name in @('Saves', 'Backups', 'BackupSaves')) {
                $cleanupPath = [IO.Path]::GetFullPath((Join-Path $cleanupDataRoot $name))
                if (-not (Test-Path -LiteralPath $cleanupPath)) { continue }
                $cleanupPath = (Resolve-Path -LiteralPath $cleanupPath).ProviderPath
                if (-not $cleanupPath.StartsWith($runPrefix, [StringComparison]::OrdinalIgnoreCase) -or
                    -not $cleanupPath.StartsWith($dataPrefix, [StringComparison]::OrdinalIgnoreCase)) {
                    throw "Refusing save cleanup outside this run's data directory: $cleanupPath"
                }
                # Resolve-Path does not dereference junctions; refuse linked paths and contents.
                $node = $cleanupPath
                while ($node -and $node.Length -ge $cleanupRunRoot.Length) {
                    if (((Get-Item -LiteralPath $node -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                        throw "Refusing save cleanup through a reparse point: $node"
                    }
                    if ($node.Equals($cleanupRunRoot, [StringComparison]::OrdinalIgnoreCase)) { break }
                    $node = Split-Path -Path $node -Parent
                }
                if (Get-ChildItem -LiteralPath $cleanupPath -Force -Recurse -Attributes ReparsePoint) {
                    throw "Refusing save cleanup containing a reparse point: $cleanupPath"
                }
                Remove-Item -LiteralPath $cleanupPath -Recurse -Force -ErrorAction Stop
            }
        } catch { Write-Warning "Isolated save cleanup failed: $($_.Exception.Message)" -WarningAction Continue }
    }
}
