param(
    [ValidateSet('github', 'rustore')]
    [string]$Flavor = 'github'
)

$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $scriptDir
$distDir = Join-Path $repoRoot 'dist'
$storeDir = Join-Path $repoRoot 'store\rustore'
$toolchain = Join-Path $env:LOCALAPPDATA 'DeskLinkToolchain'

$javac = (Get-ChildItem (Join-Path $toolchain 'jdk17') -Recurse -Filter 'javac.exe' | Select-Object -First 1).FullName
if (-not $javac) { throw "JDK 17 not found in $toolchain\jdk17" }
$javaBin = Split-Path -Parent $javac
$javaHome = Split-Path -Parent $javaBin
$jar = Join-Path $javaBin 'jar.exe'
$keytool = Join-Path $javaBin 'keytool.exe'

$env:JAVA_HOME = $javaHome
$env:PATH = "$javaBin;$env:PATH"

$sdkRoot = Join-Path $toolchain 'android-sdk'
$androidJar = Join-Path $sdkRoot 'platforms\android-34\android.jar'
$buildTools = Join-Path $sdkRoot 'build-tools\34.0.0'
$aapt2 = Join-Path $buildTools 'aapt2.exe'
$d8 = Join-Path $buildTools 'd8.bat'
$zipalign = Join-Path $buildTools 'zipalign.exe'
$apksigner = Join-Path $buildTools 'apksigner.bat'

foreach ($tool in @($androidJar, $aapt2, $d8, $zipalign, $apksigner)) {
    if (-not (Test-Path $tool)) { throw "Missing Android tool: $tool" }
}

# Generate crisp launcher PNG icons
Add-Type -AssemblyName System.Drawing
function New-RoundedRectPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $d = $r * 2
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Save-LauncherIcon([string]$outPath, [int]$size, [bool]$round) {
    $dir = Split-Path -Parent $outPath
    New-Item -ItemType Directory -Path $dir -Force | Out-Null

    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = $size * 0.04
    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, 0)),
        (New-Object System.Drawing.PointF($size, $size)),
        [System.Drawing.Color]::FromArgb(24, 36, 58),
        [System.Drawing.Color]::FromArgb(10, 14, 22)
    )
    if ($round) {
        $g.FillEllipse($bgBrush, [float]$pad, [float]$pad, [float]($size - $pad * 2), [float]($size - $pad * 2))
    } else {
        $bgPath = New-RoundedRectPath $pad $pad ($size - $pad * 2) ($size - $pad * 2) ($size * 0.22)
        $g.FillPath($bgBrush, $bgPath)
        $bgPath.Dispose()
    }
    $bgBrush.Dispose()

    $monPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(79, 140, 255), [float]($size * 0.062))
    $monPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $monPath = New-RoundedRectPath ($size * 0.17) ($size * 0.25) ($size * 0.52) ($size * 0.36) ($size * 0.055)
    $g.DrawPath($monPen, $monPath)
    $monPath.Dispose()
    $monPen.Dispose()

    $standPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(56, 217, 169), [float]($size * 0.055))
    $standPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $standPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawLine($standPen, [float]($size * 0.43), [float]($size * 0.61), [float]($size * 0.43), [float]($size * 0.71))
    $g.DrawLine($standPen, [float]($size * 0.31), [float]($size * 0.71), [float]($size * 0.55), [float]($size * 0.71))
    $standPen.Dispose()

    $phonePath = New-RoundedRectPath ($size * 0.58) ($size * 0.40) ($size * 0.24) ($size * 0.40) ($size * 0.05)
    $phoneBg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(14, 20, 32))
    $phonePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(56, 217, 169), [float]($size * 0.048))
    $g.FillPath($phoneBg, $phonePath)
    $g.DrawPath($phonePen, $phonePath)
    $phonePath.Dispose()
    $phoneBg.Dispose()
    $phonePen.Dispose()

    $g.Dispose()
    $bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

$resDir = Join-Path $scriptDir 'res'
foreach ($entry in @(
    @{ Dir = 'mipmap-hdpi'; Size = 72 },
    @{ Dir = 'mipmap-xhdpi'; Size = 96 },
    @{ Dir = 'mipmap-xxhdpi'; Size = 144 }
)) {
    Save-LauncherIcon (Join-Path $resDir "$($entry.Dir)\ic_launcher.png") $entry.Size $false
    Save-LauncherIcon (Join-Path $resDir "$($entry.Dir)\ic_launcher_round.png") $entry.Size $true
}

$buildDir = Join-Path $scriptDir 'build'
Remove-Item $buildDir -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path "$buildDir\gen", "$buildDir\classes", "$buildDir\dex", $distDir -Force | Out-Null

$manifestToUse = Join-Path $scriptDir 'AndroidManifest.xml'
$flavorSrcDir = Join-Path $scriptDir 'src-github'
if ($Flavor -eq 'rustore') {
    New-Item -ItemType Directory -Path $storeDir -Force | Out-Null
    Save-LauncherIcon (Join-Path $storeDir 'icon-512.png') 512 $false
    $flavorSrcDir = Join-Path $scriptDir 'src-rustore'

    [xml]$manifestXml = Get-Content $manifestToUse -Raw -Encoding UTF8
    $ns = New-Object System.Xml.XmlNamespaceManager($manifestXml.NameTable)
    $ns.AddNamespace('android', 'http://schemas.android.com/apk/res/android')

    $permNode = $manifestXml.SelectSingleNode("//uses-permission[@android:name='android.permission.REQUEST_INSTALL_PACKAGES']", $ns)
    if ($null -ne $permNode) {
        [void]$permNode.ParentNode.RemoveChild($permNode)
    }
    $receiverNode = $manifestXml.SelectSingleNode("//receiver[@android:name='.InstallResultReceiver']", $ns)
    if ($null -ne $receiverNode) {
        [void]$receiverNode.ParentNode.RemoveChild($receiverNode)
    }

    $manifestToUse = Join-Path $buildDir 'AndroidManifest.xml'
    $manifestXml.Save($manifestToUse)
}

Write-Output "1/6 aapt2 compile ($Flavor)..."
& $aapt2 compile --dir $resDir -o "$buildDir\res.zip"
if ($LASTEXITCODE -ne 0) { throw "aapt2 compile failed: $LASTEXITCODE" }

Write-Output "2/6 aapt2 link ($Flavor)..."
& $aapt2 link -o "$buildDir\unaligned.apk" `
    -I $androidJar `
    --manifest $manifestToUse `
    --java "$buildDir\gen" `
    --min-sdk-version 24 `
    --target-sdk-version 34 `
    --version-code 5 `
    --version-name 1.5.0 `
    --auto-add-overlay `
    "$buildDir\res.zip"
if ($LASTEXITCODE -ne 0) { throw "aapt2 link failed: $LASTEXITCODE" }

Write-Output "3/6 javac ($Flavor)..."
$javaFiles = @(
    Get-ChildItem (Join-Path $scriptDir 'src') -Recurse -Filter '*.java' | Select-Object -ExpandProperty FullName
    Get-ChildItem $flavorSrcDir -Recurse -Filter '*.java' | Select-Object -ExpandProperty FullName
    Get-ChildItem "$buildDir\gen" -Recurse -Filter '*.java' | Select-Object -ExpandProperty FullName
)
& $javac -encoding UTF-8 -source 11 -target 11 -classpath $androidJar -d "$buildDir\classes" @javaFiles
if ($LASTEXITCODE -ne 0) { throw "javac failed: $LASTEXITCODE" }

Write-Output '4/6 d8...'
$classFiles = Get-ChildItem "$buildDir\classes" -Recurse -Filter '*.class' | Select-Object -ExpandProperty FullName
& $d8 --min-api 24 --lib $androidJar --output "$buildDir\dex" @classFiles
if ($LASTEXITCODE -ne 0) { throw "d8 failed: $LASTEXITCODE" }

Write-Output '5/6 package + zipalign...'
& $jar uf "$buildDir\unaligned.apk" -C "$buildDir\dex" classes.dex
if ($LASTEXITCODE -ne 0) { throw "jar uf failed: $LASTEXITCODE" }
& $zipalign -f -p 4 "$buildDir\unaligned.apk" "$buildDir\aligned.apk"
if ($LASTEXITCODE -ne 0) { throw "zipalign failed: $LASTEXITCODE" }

$keystore = Join-Path $toolchain 'desklink.keystore'
if (-not (Test-Path $keystore)) {
    Write-Output 'Generating signing keystore...'
    & $keytool -genkeypair -noprompt `
        -keystore $keystore `
        -alias desklink `
        -keyalg RSA -keysize 2048 -validity 10000 `
        -storepass desklink123 -keypass desklink123 `
        -dname 'CN=DeskLink, O=DeskLink, C=RU'
    if ($LASTEXITCODE -ne 0) { throw "keytool failed: $LASTEXITCODE" }
}

$outApk = if ($Flavor -eq 'rustore') {
    Join-Path $storeDir 'DeskLink-RuStore.apk'
} else {
    Join-Path $distDir 'DeskLink.apk'
}
Write-Output "6/6 apksigner sign + verify ($Flavor)..."
& $apksigner sign --ks $keystore --ks-pass pass:desklink123 --ks-key-alias desklink --out $outApk "$buildDir\aligned.apk"
if ($LASTEXITCODE -ne 0) { throw "apksigner sign failed: $LASTEXITCODE" }

& $apksigner verify --verbose --print-certs $outApk
if ($LASTEXITCODE -ne 0) { throw "apksigner verify failed: $LASTEXITCODE" }

Remove-Item "$outApk.idsig" -Force -ErrorAction SilentlyContinue

& $aapt2 dump badging $outApk | Select-Object -First 12
Write-Output "--- Permissions ($Flavor) ---"
& $aapt2 dump permissions $outApk
Get-Item $outApk | Select-Object Name, Length, FullName
