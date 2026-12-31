# TExplorer

Нативный облачный файловый проводник поверх Telegram для Windows 11 (WinUI 3 / Windows App SDK 2.7 + .NET 10 + TDLib 1.8.71).

## Возможности (Stage 5)

- **Авторизация через официальный TDLib**: вход по номеру телефона (с поддержкой облачного пароля 2FA) или по QR-коду; защита `api_id`, `api_hash` и ключа зашифрованной SQLite-базы TDLib через Windows DPAPI (`%LOCALAPPDATA%\TExplorer`).
- **Дерево источников**: Избранное, пользовательские папки Telegram (`updateChatFolders`), каналы, группы и форумы с разворачиваемыми топиками (`getForumTopics`), личные чаты и архив + мгновенный фильтр источников.
- **Файловый проводник**: индексация вложений через `searchChatMessages` без пустых текстовых постов, табличный режим и сетка миниатюр, сортировка по дате/имени/размеру/типу, автоматическая догрузка при прокрутке.
- **Глобальный поиск**: поиск вложений сразу по всем доступным чатам (`searchMessages`) с переходом к чату-источнику.
- **Операции с файлами Windows**: пакетный экспорт выбранных файлов в папку Windows (`FolderPicker`), прямой Drag & Drop в Проводник Windows (`DragStarting`), Quick Look предпросмотр (`Esc`, `←`/`→`), контекстное меню правой кнопки.
- **Управление кэшем TDLib**: статистика дискового кэша по чатам и очистка в один клик (`optimizeStorage`) в разделе «Настройки и данные».

## Сборка и запуск на Windows 10/11 (x64)

Требуется установленный **.NET 10 SDK** на Windows 10 19041 или новее. Проект собирается в автономном режиме (`--self-contained true`) вместе с нативной библиотекой `tdjson.dll`.

Запустите `build.bat` двойным кликом либо выполните в PowerShell:

```powershell
$dotnet = Join-Path $env:LOCALAPPDATA 'Programs\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }
& $dotnet publish .\TExplorer.csproj -c Release -r win-x64 --self-contained true -o .\publish\win-x64
```

После сборки запустите `publish\win-x64\TExplorer.exe` (не перемещайте `.exe` отдельно от остальных файлов в папке `publish\win-x64`).
