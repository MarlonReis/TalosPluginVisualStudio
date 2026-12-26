# Takes pictures of the screen until the file "stop" exists. The file "film" gives the first part of each name, and an empty one pauses.
# Each name also has the time in milliseconds and the place of the pointer, which a copy of the screen does not show.
param([Parameter(Mandatory)][string]$Folder)
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$hash = [System.Security.Cryptography.MD5]::Create()
$area = [System.Drawing.Rectangle]::new(0, 0, 1600, 852)
$last = ''; $film = ''; $clock = [Diagnostics.Stopwatch]::StartNew()
while (!(Test-Path "$Folder/stop")) {
    try {
        $now = "$(Get-Content "$Folder/film" -Raw -ErrorAction SilentlyContinue)".Trim()
        if ($now -ne $film) { $film = $now; $clock.Restart(); $last = '' }
        if ($film) {
            $time = $clock.ElapsedMilliseconds
            $place = [System.Windows.Forms.Cursor]::Position
            $image = [System.Drawing.Bitmap]::new($area.Width, $area.Height)
            $graphics = [System.Drawing.Graphics]::FromImage($image)
            $graphics.CopyFromScreen($area.Location, [System.Drawing.Point]::Empty, $area.Size)
            $graphics.Dispose()
            $stream = [IO.MemoryStream]::new()
            $image.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png); $image.Dispose()
            $bytes = $stream.ToArray()
            $name = [Convert]::ToHexString($hash.ComputeHash($bytes)) + $place
            if ($name -ne $last) { $last = $name; [IO.File]::WriteAllBytes("$Folder/$film-$('{0:d6}' -f $time)-$($place.X)-$($place.Y).png", $bytes) }
        }
    } catch { }
    Start-Sleep -Milliseconds 60
}
