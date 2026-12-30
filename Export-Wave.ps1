param([Parameter(Mandatory=$true)][string]$Wave)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$path=(Resolve-Path -LiteralPath $Wave).Path
$wav=[System.IO.File]::ReadAllBytes($path)
$rate=[BitConverter]::ToInt32($wav,24)
if ([BitConverter]::ToUInt16($wav,20) -ne 3 -or [BitConverter]::ToUInt16($wav,22) -ne 2 -or $rate -lt 8000 -or (($wav.Length-56)/(8*$rate)) -notin @(5,10,15,20,30)) {throw 'Expected a stereo float WAV from HapticScope.'}
$duration=($wav.Length-56)/(8*$rate)
$meta=Import-Csv -LiteralPath (Join-Path (Split-Path -Parent $path) 'metrics.csv') | Where-Object 文件 -eq ([IO.Path]::GetFileName($path)) | Select-Object -First 1
$title=if ($meta.动作 -eq 'test') {'未标注动作  /  实机试录'} else {"$($meta.组别)  ·  $($meta.动作)"}
$bitmap = [Drawing.Bitmap]::new(1280,520)
$g = [Drawing.Graphics]::FromImage($bitmap)
$g.Clear([Drawing.Color]::FromArgb(248,250,250))
$g.TextRenderingHint=[Drawing.Text.TextRenderingHint]::AntiAliasGridFit
$brush=[Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(23,49,64))
$minor=[Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(70,97,110))
$grid=[Drawing.Pen]::new([Drawing.Color]::FromArgb(215,225,230),1)
$labels=[Drawing.Font]::new('Microsoft YaHei UI',12)
$heading=[Drawing.Font]::new('Microsoft YaHei UI',19,[Drawing.FontStyle]::Bold)
$pens=@([Drawing.Pen]::new([Drawing.Color]::FromArgb(0,126,118),1.3),[Drawing.Pen]::new([Drawing.Color]::FromArgb(184,84,32),1.3))
try {
    $g.DrawString("DualSense    /    $title",$heading,$brush,35,20)
    $g.DrawString("USB    ·    $rate Hz    /    $duration s     •     主频估计 $($meta.主频估计_Hz) Hz     •     有效时长 $($meta.有效_ms) ms     •     峰值 $($meta.峰值_dBFS) dBFS",$labels,$minor,38,68)
    $g.FillRectangle([Drawing.Brushes]::White,104,108,1120,318)
    for($j=0;$j -le 10;$j++){
        $x=104+$j*112
        $g.DrawLine($grid,$x,108,$x,426)
        $g.DrawString("$($j*$duration/10) s",$labels,$minor,($x-14),433)
    }
    $samples=[float[]]::new(2*$duration*$rate)
    [Buffer]::BlockCopy($wav,56,$samples,0,($wav.Length-56))
    for($c=0;$c -le 1;$c++){
        $mid=188+$c*158
        $g.DrawLine($grid,104,$mid,1224,$mid)
        $g.DrawString(@('左  3','右  4')[$c],$labels,$brush,36,($mid-13))
        for($k=0;$k -lt 1120;$k++){
            $low=1.0; $hi=-1.0
            $start=[int]($k*$duration*$rate/1120);$end=[int](($k+1)*$duration*$rate/1120)
            for($j=$start;$j -lt $end;$j++){
                $v=$samples[2*$j+$c];if($v -lt $low){$low=$v};if($v -gt $hi){$hi=$v}
            }
            $g.DrawLine($pens[$c],[single](104+$k),[single]($mid-$hi*77),[single](104+$k),[single]($mid-$low*77+0.8))
        }
    }
    $g.DrawString("HapticScope    /    纵轴 ±1.0 满幅    ·    手柄播放端点第 3、4 声道    ·    $($meta.提示)",$labels,$minor,35,478)
    $out=[IO.Path]::ChangeExtension($path,'.png')
    $bitmap.Save($out,[Drawing.Imaging.ImageFormat]::Png)
    Write-Output $out
}finally{
    $g.Dispose();$bitmap.Dispose();$grid.Dispose();$labels.Dispose();$heading.Dispose();$brush.Dispose();$minor.Dispose();foreach($pen in $pens){$pen.Dispose()}
}

