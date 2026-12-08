# Run interactively in your own PowerShell under the Windows account that will run KD_Restaurant.
# Does not connect to SQL Server, send email, start the app or change source/appsettings.
# Windows User environment variables are user-scoped configuration, not an encrypted vault.
$ErrorActionPreference='Stop'
$expectedOwner='KHACDUC204\Khacduc204'
if([Security.Principal.WindowsIdentity]::GetCurrent().Name -cne $expectedOwner){throw 'Wrong Windows account. Configure the actual application account explicitly.'}
$keys=@('Smtp__Host','Smtp__Port','Smtp__EnableSsl','Smtp__UserName','Smtp__Password','Smtp__FromEmail','Smtp__FromName')
if(@($keys|Where-Object{![string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($_,'User'))}).Count -gt 0){throw 'Existing User SMTP configuration found. No values overwritten; review locally before making changes.'}
$gmail=(Read-Host 'Gmail chu nha hang (nhap truc tiep tren may, khong gui vao chat)').Trim()
if($gmail -notmatch '^[A-Za-z0-9.!#$%&''*+/=?^_`{|}~-]+@gmail\.com$'){throw 'A valid Gmail address is required; nothing changed.'}
$secure=Read-Host 'Gmail App Password (hidden input; do not paste into chat)' -AsSecureString
$pointer=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
try{
    $plain=[Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer).Replace(' ','')
    if($plain -notmatch '^[A-Za-z]{16}$'){throw 'Expected a 16-letter Gmail App Password. Nothing changed.'}
    # Do not echo, log, include in command line, or serialize any of these values.
    [Environment]::SetEnvironmentVariable('Smtp__Host','smtp.gmail.com','User')
    [Environment]::SetEnvironmentVariable('Smtp__Port','587','User')
    [Environment]::SetEnvironmentVariable('Smtp__EnableSsl','true','User')
    [Environment]::SetEnvironmentVariable('Smtp__UserName',$gmail,'User')
    [Environment]::SetEnvironmentVariable('Smtp__Password',$plain,'User')
    [Environment]::SetEnvironmentVariable('Smtp__FromEmail',$gmail,'User')
    [Environment]::SetEnvironmentVariable('Smtp__FromName','KD_Restaurant','User')
    Write-Output 'User SMTP variables configured. Password was not printed or written to source/appsettings.'
    Write-Output 'Open a new terminal for the same account before launching the application. No email has been sent.'
}finally{
    $plain=$null
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer)
    $secure.Dispose()
}
