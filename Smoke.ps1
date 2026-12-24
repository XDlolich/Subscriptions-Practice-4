param([int]$Port=5188)
$ErrorActionPreference='Stop'
$today=[DateTime]::UtcNow.ToString('yyyy-MM-dd')
function Invoke-Smoke($method,$path,$expected,$body=$null,$token=$null) {
    $options=@('-sS','--max-time','15','-X',$method,'-w',"`n%{http_code}")
    if ($token) {$options+=@('-H',"Authorization: Bearer $token")}
    if ($body) {$options+=@('-H','Content-Type: application/json','--data-binary','@-')}
    $response=($body | ConvertTo-Json -Compress) | curl.exe @options "http://localhost:$Port/api/$path"
    if ($LASTEXITCODE) {throw 'curl failed'}
    $lines=@($response)
    $code=$lines[-1]
    Write-Host "$method /api/$path  $code (expected $expected)"
    if ($code -ne "$expected") {throw 'Unexpected status'}
    if ($code -ne '204') {return ($lines[0..($lines.Length-2)] -join "`n" | ConvertFrom-Json)}
}
function New-SmokeUser {
    $account=@{email="$(New-Guid)@example.org";password=(New-Guid).ToString()}
    $null=Invoke-Smoke POST auth/register 201 $account
    (Invoke-Smoke POST auth/login 200 $account).accessToken
}
Invoke-Smoke GET subscriptions 401 | ConvertTo-Json -Depth 4
$a=New-SmokeUser
$b=New-SmokeUser
$data=@{name='Cinema';amount=199;category='entertainment';period='monthly';nextPaymentDate=$today}
$item=Invoke-Smoke POST subscriptions 201 $data $a
$path="subscriptions/$($item.id)"
Invoke-Smoke GET subscriptions 200 $null $a | ConvertTo-Json -Depth 4
$data.amount=240.50
Invoke-Smoke PUT $path 200 $data $a | ConvertTo-Json -Depth 4
Invoke-Smoke GET "$path/payments" 404 $null $b | ConvertTo-Json -Depth 4
$pay=@{dueDate=$today;paidOn=$today}
Invoke-Smoke POST "$path/payments" 201 $pay $a | ConvertTo-Json -Depth 4
Invoke-Smoke POST "$path/payments" 409 $pay $a | ConvertTo-Json -Depth 4
Invoke-Smoke GET "$path/payments" 200 $null $a | ConvertTo-Json -Depth 4
$report=Invoke-Smoke GET "reports/expenses?from=$today&to=$today" 200 $null $a
$report | ConvertTo-Json -Depth 4
if ($report.total -ne 240.50) {throw 'Incorrect total'}
Invoke-Smoke DELETE $path 204 $null $a | ConvertTo-Json -Depth 4
Invoke-Smoke GET subscriptions 200 $null $a | ConvertTo-Json -Depth 4

