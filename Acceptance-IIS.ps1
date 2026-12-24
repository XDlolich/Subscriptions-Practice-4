param()
$ErrorActionPreference='Stop'
$base='http://127.0.0.1:5197'
function Request-Api($method,$path,$status,$body=$null,$token=$null){
 $opt=@('-sS','--max-time','30','-X',$method,'-w',"`n%{http_code}")
 if($token){$opt+=@('-H',"Authorization: Bearer $token")}
 if($body){$opt+=@('--json','@-')}
 $r=@($body|ConvertTo-Json -Compress|curl.exe @opt "$base/api/$path")
 Write-Host "$method /api/$path -> $($r[-1]) (expected $status)"
 if($LASTEXITCODE -or $r[-1] -ne "$status"){throw 'Status mismatch'}
 if($status -ne 204){$r[0]|ConvertFrom-Json}
}
function Check-Result($ok,$msg){if(!$ok){throw $msg}; Write-Host "PASS | $msg"}
function New-Account {
 $user=@{email="$(New-Guid)@example.org";password=(New-Guid).ToString()}
 $null=Request-Api POST auth/register 201 $user
 return $user
}
Write-Host "IIS | 127.0.0.1:5197 | SubscriptionsPractice4"
 $d=[datetime]::UtcNow.Date;$today=$d.ToString('yyyy-MM-dd')
 $report="reports/expenses?from=$today&to=$today"
 $a=New-Account;$b=New-Account
 $ta=(Request-Api POST auth/login 200 $a).accessToken
 $tb=(Request-Api POST auth/login 200 $b).accessToken

$yesterday=$d.AddDays(-1).ToString('yyyy-MM-dd')
$cinema=@{name='Cinema';amount=240.50;category='entertainment';period='monthly';nextPaymentDate=$today}
$storage=@{name='Storage';amount=59.50;category='other';period='yearly';nextPaymentDate=$today}
$one=Request-Api POST subscriptions 201 $cinema $ta
$two=Request-Api POST subscriptions 201 $storage $ta
$x="subscriptions/$($one.id)"
$y="subscriptions/$($two.id)"
$early=@{dueDate=$today;paidOn=$yesterday}
$now=@{dueDate=$today;paidOn=$today}
$null=Request-Api POST "$x/payments" 201 $early $ta
$null=Request-Api POST "$y/payments" 201 $now $ta
$null=Request-Api POST "$x/payments" 409 $early $ta
$list=@(Request-Api GET subscriptions 200 $null $ta)
Check-Result ($list.Count -eq 2 -and $list[0].nextPaymentDate -eq $d.AddMonths(1).ToString('yyyy-MM-dd') -and $list[1].nextPaymentDate -eq $d.AddYears(1).ToString('yyyy-MM-dd')) 'Periods: one month and one year'
function Assert-Expenses($from,$to,$token,$sum,$movie,$disk){
    $r=Request-Api GET "reports/expenses?from=$from&to=$to" 200 $null $token
    Check-Result ($r.total -eq $sum -and ($r.byCategory.category -join ',') -eq 'entertainment,education,other' -and $r.byCategory[0].amount -eq $movie -and $r.byCategory[1].amount -eq 0 -and $r.byCategory[2].amount -eq $disk) "Total $sum | entertainment $movie | education 0 | other $disk"
}
Assert-Expenses $yesterday $yesterday $ta 240.50 240.50 0
Assert-Expenses $today $today $ta 59.50 0 59.50
Assert-Expenses $yesterday $today $ta 300 240.50 59.50
$null=Request-Api GET "$x/payments" 404 $null $tb
$null=Request-Api DELETE $y 404 $null $tb
Assert-Expenses $yesterday $today $tb 0 0 0
$cinema.amount=399
$cinema.category='education'
$cinema.nextPaymentDate=$list[0].nextPaymentDate
$null=Request-Api PUT $x 200 $cinema $ta
Request-Api DELETE $x 204 $null $ta
Request-Api DELETE $x 204 $null $ta
$null=Request-Api POST "$x/payments" 409 @{dueDate=$cinema.nextPaymentDate;paidOn=$today} $ta
$ta=(Request-Api POST auth/login 200 $a).accessToken
$history=@(Request-Api GET "$x/payments" 200 $null $ta)
Check-Result ($history.Count -eq 1 -and $history[0].paidOn -eq $yesterday -and $history[0].amount -eq 240.50 -and $history[0].category -eq 'entertainment') 'One original payment after cancellation'
$items=@(Request-Api GET subscriptions 200 $null $ta)
Check-Result ($items.Count -eq 2 -and !$items[0].isActive -and $items[1].isActive -and $items[0].amount -eq 399) 'Only Cinema cancelled, current tariff 399'
Assert-Expenses $yesterday $today $ta 300 240.50 59.50
