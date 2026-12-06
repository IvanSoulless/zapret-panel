# Zapret Panel 1.0.0 для Windows x64

Графическая оболочка для стабильных релизов [Flowseal Zapret](https://github.com/Flowseal/zapret-discord-youtube) с отдельным управлением локальным Telegram-прокси. В архиве программы нет сетевого драйвера Zapret; административные права могут потребоваться для запуска профилей.

**[Скачать ZIP для Windows x64](https://github.com/IvanSoulless/zapret-panel/releases/tag/v1.0.0)**. Распакуйте весь архив, затем запустите `ZapretPanel.exe`. Сборка не подписана. Контрольная сумма SHA-256 опубликована рядом с архивом.

- Светлая, тёмная и системная темы. Быстрый поиск, быстрый проход по всем профилям и полная проверка в подробностях.
- Discord и YouTube проверяются по HTTPS. Миллисекунды показывают время до ответа, а не задержку голосового чата или время открытия видео. Если оба адреса доступны напрямую, панель не рекомендует профиль по этой проверке.
- Автосмена ALT выключена по умолчанию. При включении может кратко прерывать связь во время повторной проверки.
- Для Telegram: «Включить» → «Подключить Telegram» → подтвердить в Telegram Desktop. В ZIP входит неизменённый [Flowseal TG WS Proxy v1.12.0](https://github.com/Flowseal/tg-ws-proxy/releases/tag/v1.12.0) и его лицензия MIT. Отдельно скачивать его не нужно.
- Программа не устанавливает служб и не добавляет автозапуск Windows.

Проверено: сборка, автоматические проверки интерфейса и обе темы при масштабе 125%, структура архива и контрольная сумма Telegram-компонента. Звонки, воспроизведение видео и подключение Telegram на разных сетях не проверены.

Визуальный референс: [DreddZapret](https://github.com/PiloTDredd/DreddZapret).

## Сборка из исходников

В PowerShell из папки `gui`:

```powershell
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:winexe /platform:anycpu /optimize+ /win32manifest:dpi.manifest /out:ZapretPanel.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll ZapretPanel.cs Version.cs
```
