# Daywalker artwork

DaywalkerLogo.png is the user's original PNG, unchanged. The UI crops only the unused margin with a WPF CroppedBitmap (12,24,272,166).
Daywalker.ico and DaywalkerIcon.png contain the monogram extracted from source rectangle (54,29,205,110), fitted within 232x232 and centered on a 256x256 #09212B background. ICO sizes: 16,24,32,48,64,128,256. No logo redesign or generated lettering was used.

Reproduce using ImageMagick:
```
convert DaywalkerLogo.png -crop 205x110+54+29 +repage -resize 232x232 -background '#09212B' -gravity center -extent 256x256 -define icon:auto-resize=256,128,64,48,32,24,16 Daywalker.ico
convert 'Daywalker.ico[0]' DaywalkerIcon.png
```
