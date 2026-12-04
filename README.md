# D2PT Hero Grid Installer

Программа для Windows: скачивает hero grid с https://dota2protracker.com/meta-hero-grids
(Most Played / High Winrate / D2PT Rating) и устанавливает в папку Dota 2 выбранного аккаунта Steam.

## Скачать

Прямая ссылка: https://github.com/vstrvlno/D2PTGridInstaller/raw/main/D2PTGridInstaller.exe

![screenshot](docs/screenshot.png)

## Что делает

- Находит Steam и все аккаунты в `userdata` (с никами и аватарками), даёт выбрать нужный.
- Загружает страницу D2PT в скрытом встроенном браузере и сама нажимает кнопку скачивания выбранной сетки (сайт отдаёт файл только по клику). Сайт можно показать, если автоматически не получилось.
- Делает бэкап: `hero_grid_config_backup.json` рядом с конфигом + копия с датой в `Документы\D2PT Hero Grid Backups\<ID>`.
- Кладёт новый файл как `...\userdata\<ID>\570\remote\cfg\hero_grid_config.json`.
- Кнопка «Восстановить из бэкапа».

Нужна Windows 10/11 x64 и Microsoft Edge WebView2 Runtime (обычно уже установлен).

## Сборка

```
dotnet publish -c Release -o out
```
