$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/../../docs/deployment/Test-VnpaySandboxConfiguration.ps1" -LibraryOnly
$script:checks = 0
function Assert-Preflight($condition, $label) {
    if (-not $condition) { throw "FAIL: $label" }
    $script:checks++
    Write-Output "PASS: $label"
}
$template = Get-Content -Raw "$PSScriptRoot/../../docs/deployment/VnpaySandbox.settings.example.json" | ConvertFrom-Json
Assert-Preflight (-not $template.Vnpay.Enabled -and -not $template.PaymentLedger.Enabled) 'sample feature flags disabled'
Assert-Preflight ([string]::IsNullOrEmpty($template.Vnpay.Sandbox.HashSecret) -and [string]::IsNullOrEmpty($template.Vnpay.Sandbox.TmnCode)) 'sample contains no merchant credentials'
$none = Test-VnpaySandboxConfiguration -Settings @{}
Assert-Preflight (-not $none.ConfigurationCandidateComplete -and $none.MissingKeys.Count -eq 5) 'missing settings block readiness'
$fake = @{
    Vnpay__Environment='Sandbox';Vnpay__Sandbox__PaymentUrl='https://sandbox.vnpayment.vn/paymentv2/vpcpay.html'
    Vnpay__Sandbox__TmnCode='FIXTURE1';Vnpay__Sandbox__HashSecret='SYNTHETIC-CONFIG-ONLY'
    Vnpay__Sandbox__ReturnUrl='https://fixture.example/Vnpay/Return';Vnpay__Sandbox__IpnUrl='https://fixture.example/Vnpay/Ipn'
    SandboxFixture__Server='(localdb)\MSSQLLocalDB';SandboxFixture__Database=('KD_VnpaySandbox_P32_Test_' + ('a' * 32))
}
$candidate = Test-VnpaySandboxConfiguration -Settings $fake
$registered = $fake.Clone(); $registered.Vnpay__Sandbox__PaymentUrl = 'https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html'
Assert-Preflight ((Test-VnpaySandboxConfiguration $registered).ConfigurationCandidateComplete) 'registered Sandbox test endpoint accepted'
$registered.Vnpay__Sandbox__PaymentUrl = 'https://sandbox.vnpaytest.vn.attacker.example/paymentv2/vpcpay.html'
Assert-Preflight (-not (Test-VnpaySandboxConfiguration $registered).ConfigurationCandidateComplete) 'lookalike Sandbox host rejected'
Assert-Preflight ($candidate.ConfigurationCandidateComplete -and -not $candidate.SandboxPaymentVerified -and -not $candidate.ApplicationStarted) 'synthetic syntax validation never claims a Sandbox transaction'
Assert-Preflight (($candidate | ConvertTo-Json) -notmatch 'SYNTHETIC-CONFIG-ONLY|FIXTURE1|fixture.example') 'diagnostic never emits credential or endpoint values'
$wrong = $fake.Clone(); $wrong.Vnpay__Environment = 'Production'
Assert-Preflight (-not (Test-VnpaySandboxConfiguration $wrong).ConfigurationCandidateComplete) 'Production environment rejected'
$wrong = $fake.Clone(); $wrong.SandboxFixture__Server = 'forbidden-server'
Assert-Preflight (-not (Test-VnpaySandboxConfiguration $wrong).ConfigurationCandidateComplete) 'non-LocalDB server rejected without connection'
$wrong = $fake.Clone(); $wrong.SandboxFixture__Database = 'KD_VnpayPhase2_Test_previous'
Assert-Preflight (-not (Test-VnpaySandboxConfiguration $wrong).ConfigurationCandidateComplete) 'previous fixture not permitted'
foreach ($endpoint in @('http://fixture.example/Vnpay/Ipn','https://localhost/Vnpay/Ipn','https://fixture.example/Vnpay/Ipn?secret=value','https://user:pass@fixture.example/Vnpay/Ipn')) {
    $wrong = $fake.Clone(); $wrong.Vnpay__Sandbox__IpnUrl = $endpoint
    Assert-Preflight (-not (Test-VnpaySandboxConfiguration $wrong).ConfigurationCandidateComplete) 'unsafe callback URL syntax rejected offline'
}
Write-Output "PASS: $script:checks focused Sandbox configuration assertions. No SQL, HTTP, provider, environment mutation or application startup."
