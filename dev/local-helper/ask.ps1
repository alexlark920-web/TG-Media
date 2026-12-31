# Asks the local model for a draft. Its answer is always reviewed, built and tested before use.
# Set up once: ollama create tg-media-helper -f dev\local-helper\Modelfile
param([Parameter(Mandatory)][string]$Task, [string[]]$Files = @(), [int]$TimeoutSec = 110)
$prompt = $Task
foreach ($file in $Files) { $prompt += "`n`n// $(Split-Path $file -Leaf)`n" + (Get-Content $file -Raw -Encoding utf8) }
if ($prompt.Length -gt 9000) { throw "Too long for the model ($($prompt.Length) characters): pass only the lines it needs." }
$body = @{ model = 'tg-media-helper'; prompt = $prompt; stream = $false; think = $false; keep_alive = '2m' } | ConvertTo-Json
$answer = Invoke-RestMethod http://127.0.0.1:11434/api/generate -Method Post -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body)) -TimeoutSec $TimeoutSec
if ($answer.done_reason -eq 'length') { Write-Warning 'The answer was cut off.' }
$answer.response