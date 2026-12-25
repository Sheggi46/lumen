<p align="center"><img src="cover.png" width="480" alt="Lumen"></p>

<p align="center"><strong>Preview eight ARGB effects and schedule shutdown or sleep on Windows. Connect an Arduino Nano to control the lights.</strong></p>

<p align="center">C# · WPF · .NET 9 · Arduino · FastLED</p>

<p align="center"><a href="#quick-start">Quick start</a> &nbsp; · &nbsp; <a href="#screenshots">Screenshots</a> &nbsp; · &nbsp; <a href="README.ru.md">Русский</a> &nbsp; · &nbsp; <a href="https://github.com/Sheggi46/lumen/releases/latest">Download</a></p>

![Lighting, timer and controller settings](media/demo.gif)

*Windows interface in Russian, captured without a controller attached.*

## Quick start

Download [Lumen.exe](https://github.com/Sheggi46/lumen/releases/latest) for Windows x64. Install the .NET 9 Desktop Runtime if needed.

Open **Подсветка** and click the power icon to preview an effect. Adjust brightness with **Яркость**. Under **Таймер**, choose shutdown or sleep, set a delay and start the countdown. Keep Lumen running in the system tray.

## Screenshots

<a href="media/Light.png"><img width="49%" src="media/Light.png" alt="Lighting controls"></a>
<a href="media/Timer.png"><img width="49%" src="media/Timer.png" alt="Power timer"></a>

## Optional controller

Open [LumenController.ino](firmware/LumenController/LumenController.ino) in Arduino IDE, install FastLED 3.10.9 and upload to a classic Nano or Uno with an ATmega328P. Connect the board over USB. The sketch uses D6 for data and expects a compatible 5 V addressable input. Check your hub's pinout and sync mode before wiring.

The firmware compiled for Nano and Uno. Serial communication was tested with a simulator. Physical hub compatibility remains unverified.

## Build from source

Run on Windows with the .NET 9 SDK.

```powershell
dotnet run --project Lumen/Lumen.csproj -c Release
```

