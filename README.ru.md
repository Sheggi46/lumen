<p align="center"><img src="cover.png" width="480" alt="Lumen"></p>

<p align="center"><strong>Выбирай один из восьми эффектов ARGB и ставь таймер выключения или сна. Для управления подсветкой подключи Arduino Nano.</strong></p>

<p align="center">C# · WPF · .NET 9 · Arduino · FastLED</p>

<p align="center"><a href="#быстрый-старт">Быстрый старт</a> &nbsp; · &nbsp; <a href="#скриншоты">Скриншоты</a> &nbsp; · &nbsp; <a href="README.md">English</a> &nbsp; · &nbsp; <a href="https://github.com/Sheggi46/lumen/releases/latest">Скачать</a></p>

![Подсветка, таймер и настройки](media/demo.gif)

*Снимки сделаны без подключённого контроллера.*

## Быстрый старт

Скачай [Lumen.exe](https://github.com/Sheggi46/lumen/releases/latest) для Windows x64. Для запуска нужен .NET 9 Desktop Runtime.

На вкладке **Подсветка** нажми кнопку питания в центре кольца. Выбери эффект, цвет, яркость и скорость. На вкладке **Таймер** можно выбрать выключение ПК, сон или отключение подсветки. Первые два режима работают без платы. Оставь приложение запущенным в трее до конца отсчёта.

## Скриншоты

<a href="media/Light.png"><img width="49%" src="media/Light.png" alt="Подсветка"></a>
<a href="media/Timer.png"><img width="49%" src="media/Timer.png" alt="Таймер"></a>

## Подключение контроллера

Открой [LumenController.ino](firmware/LumenController/LumenController.ino) в Arduino IDE, установи FastLED 3.10.9 и загрузи скетч на классическую Nano или Uno с ATmega328P. Подключи плату по USB. Прошивка передаёт данные через D6 на совместимый вход 5 В ARGB. Перед подключением сверь распиновку и режим синхронизации с инструкцией хаба.

Прошивка собрана для Nano и Uno. Связь проверена на эмуляторе. С реальным хабом испытаний пока не было.

## Сборка из исходников

В Windows с установленным .NET 9 SDK выполни команду из корня проекта.

```powershell
dotnet run --project Lumen/Lumen.csproj -c Release
```

