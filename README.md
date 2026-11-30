# ctrl_v4

Колесо вставки для Ctrl+V

Удерживайте V чуть дольше — вокруг появятся курсора секции: таблица, простой текст, список или одна из последних копий.

Автор: Yury Mikhno

[![C#](https://img.shields.io/badge/C%23-239120?style=for-the-badge&logo=csharp&logoColor=white)](https://learn.microsoft.com/dotnet/csharp/)
[![.NET](https://img.shields.io/badge/.NET-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Windows](https://img.shields.io/badge/Windows-0078D6?style=for-the-badge&logo=windows&logoColor=white)](https://www.microsoft.com/windows)
[![macOS](https://img.shields.io/badge/macOS-000000?style=for-the-badge&logo=apple&logoColor=white)](https://www.apple.com/macos/)
[![Linux](https://img.shields.io/badge/Linux-FCC624?style=for-the-badge&logo=linux&logoColor=black)](https://kernel.org/)

---

Удобный инструмент для работы с Markdown файлами и кодом. Короткое Ctrl+V по-прежнему вставляет текст как обычно. Все данные хранятся на вашем компьютере и никуда не отправляются.

---

## Что внутри

* **Секции.** Таблица, простой текст и список. Каждая появляется только когда подходит к тому, что скопировано.
* **Последние копии.** Десять последних текстов, новые сверху. Наведите на секцию — под диском откроется список.
* **Свой цвет.** Правый клик по значку в трее, пункт сразу после Sections. Круглая палитра, как в Фотошопе.
* **Обычная вставка не ломается.** Быстрое Ctrl+V, поля пароля и чужие сочетания с Shift, Alt или Win колесо не трогает.

---

## Запуск

### Windows 10 и 11

Один и тот же `ctrl_v4.exe` запускается на Windows 10 и Windows 11. Дважды щёлкните **`ctrl_v4.exe`**. Окно не появится: программа сидит в трее. Закрывается пунктом Quit.

С первого запуска она стартует вместе с Windows. Это выключается в трее, пункт Start with Windows.

Готовый файл лежит в [релизах](https://github.com/Duneholy/ctrl_v4/releases). В клоне репозитория его нет: соберите сами из `src/ctrl_v4`.

### macOS

На Mac вставка — это Command+V. Удерживайте Command и V чуть дольше: колесо откроется так же.

1. Установите Python 3.
2. В Терминале откройте папку репозитория и выполните `bash macos/run.command`.
3. При первом запуске macOS попросит доступ к устройствам ввода. Разрешите его в «Системные настройки → Конфиденциальность и безопасность → Универсальный доступ» (или «Мониторинг ввода»).

Значок `ctrl_v4` появится в строке меню.

### Linux

Нужен сеанс X11 (или XWayland). Wayland без X11 глобальную клавишу Ctrl+V не отдаёт.

1. Установите Python 3 и пакет `xclip`.
2. Выполните `bash linux/run.sh`.

Значок появится в трее.

---

## С чего начать

1. Запустите `ctrl_v4.exe`.
2. Скопируйте текст и зажмите Ctrl+V чуть дольше обычного.
3. Наведите на секцию и отпустите V. Esc или центр диска ничего не вставляют.
4. Цвет подсветки меняется правым кликом по значку в трее.

---

## Как устроено

```
src/ctrl_v4/         # Windows 10 и 11
macos/               # macOS
linux/               # Linux (X11)
shared/              # общая логика секций для macOS и Linux
```

Настройки и короткий журнал на Windows лежат в `%APPDATA%\ctrl_v4`. На macOS это `~/Library/Application Support/ctrl_v4`, на Linux — `~/.config/ctrl_v4`. В журнал попадает только то, что произошло, не сам скопированный текст. Последние копии живут в памяти, пока программа запущена.

Стек: **C#**, **.NET**, **WPF**.

---

## Лицензия

[MIT](LICENSE) © Yury Mikhno, 2026
