# D2PT Hero Grid Installer

Программа для Windows: скачивает hero grid с https://dota2protracker.com/meta-hero-grids
(Most Played / High Winrate / D2PT Rating) и устанавливает в папку Dota 2 выбранного аккаунта Steam.

## Скачать

Прямая ссылка: https://github.com/vstrvlno/D2PTGridInstaller/raw/main/D2PTGridInstaller.exe

## Что делает

- Находит Steam и все аккаунты в `userdata`, даёт выбрать нужный.
- Открывает страницу D2PT внутри программы, скачивание запускается кликом (автоматически кнопкой «Скачать и установить» или вручную на странице).
- Делает бэкап: `hero_grid_config_backup.json` рядом с конфигом + копия с датой в `Документы\D2PT Hero Grid Backups\<ID>`.
- Кладёт новый файл как `...\userdata\<ID>\570\remote\cfg\hero_grid_config.json`.
- Кнопка «Восстановить из бэкапа».

Нужна Windows 10/11 x64 и Microsoft Edge WebView2 Runtime (обычно уже установлен).

## Сборка

```
dotnet publish -c Release -o out
```
