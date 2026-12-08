param([switch]$LibraryOnly)

# Offline presence/syntax checks only. Never opens SQL, HTTP, a tunnel or an application.
# No secret/signature/URL query/credential value is included in the returned diagnostic.
function Test-VnpaySandboxConfiguration {
    param([System.Collections.IDictionary]$Settings)
    $missing = @()
    foreach ($key in @('Vnpay__Sandbox__TmnCode','Vnpay__Sandbox__HashSecret','Vnpay__Sandbox__ReturnUrl','Vnpay__Sandbox__IpnUrl','SandboxFixture__Database')) {
        if ([string]::IsNullOrWhiteSpace([string]$Settings[$key])) { $missing += $key }
    }
    $merchantValid = [string]$Settings['Vnpay__Sandbox__TmnCode'] -cmatch '^[A-Za-z0-9]{8}$'
    $endpointValid = $true
    foreach ($key in @('Vnpay__Sandbox__ReturnUrl','Vnpay__Sandbox__IpnUrl')) {
        $candidate = $null
        if (-not [Uri]::TryCreate([string]$Settings[$key], [UriKind]::Absolute, [ref]$candidate)) { $endpointValid = $false; continue }
        if ($candidate.Scheme -ne 'https' -or $candidate.IsLoopback -or $candidate.UserInfo -ne '' -or $candidate.Query -ne '' -or $candidate.Fragment -ne '') { $endpointValid = $false }
    }
    $fixtureValid = [string]$Settings['SandboxFixture__Server'] -ceq '(localdb)\MSSQLLocalDB' -and
        [string]$Settings['SandboxFixture__Database'] -cmatch '^KD_VnpaySandbox_P32_Test_[a-f0-9]{32}$'
    $sandboxOnly = [string]$Settings['Vnpay__Environment'] -ceq 'Sandbox' -and
        [string]$Settings['Vnpay__Sandbox__PaymentUrl'] -cin @('https://sandbox.vnpayment.vn/paymentv2/vpcpay.html','https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html')
    [pscustomobject]@{
        MissingKeys = @($missing)
        MerchantFormatValid = $merchantValid
        EndpointSyntaxValid = $endpointValid
        NewFixtureNameSyntaxValid = $fixtureValid
        SandboxOnly = $sandboxOnly
        ConfigurationCandidateComplete = ($missing.Count -eq 0 -and $merchantValid -and $endpointValid -and $fixtureValid -and $sandboxOnly)
        PublicEndpointReachability = 'NOT_CHECKED'
        DatabaseIdentityAndAbsence = 'NOT_CHECKED'
        ProviderCredentialsAccepted = 'NOT_CHECKED'
        ApplicationStarted = $false
        SandboxPaymentVerified = $false
    }
}

if (-not $LibraryOnly) {
    $settings = @{}
    foreach ($key in @('Vnpay__Environment','Vnpay__Sandbox__PaymentUrl','Vnpay__Sandbox__TmnCode','Vnpay__Sandbox__HashSecret','Vnpay__Sandbox__ReturnUrl','Vnpay__Sandbox__IpnUrl','SandboxFixture__Server','SandboxFixture__Database')) {
        $settings[$key] = [Environment]::GetEnvironmentVariable($key, [EnvironmentVariableTarget]::Process)
    }
    Test-VnpaySandboxConfiguration -Settings $settings | ConvertTo-Json -Depth 4
}
