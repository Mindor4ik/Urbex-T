<div align="center">

<img src="desktop/assets/icon.png" alt="Urbex-T" width="96" height="96" />

# URBEX-T

**Автономный цифровой полевой PDA для исследований, картографии, локальных баз объектов, архива и радиосвязи**

[![GitHub Release](https://img.shields.io/badge/Releases-Android%20APK%20%2B%20Windows%20EXE-5B9D72?style=for-the-badge&logo=github)](https://github.com/Mindor4ik/Urbex-T/releases/latest)
[![Android](https://img.shields.io/badge/Android-Kotlin%20%2B%20Compose-1B2E24?style=for-the-badge&logo=android&logoColor=6DB386)](./android)
[![Windows](https://img.shields.io/badge/Windows-.NET%208%20WPF-1B2E24?style=for-the-badge&logo=windows&logoColor=6DB386)](./desktop)
[![Web](https://img.shields.io/badge/Web-React%2019%20%2B%20TS-1B2E24?style=for-the-badge&logo=react&logoColor=6DB386)](./src)

[Возможности](#-ключевые-возможности) •
[Платформы](#-три-платформы--единая-база) •
[Скачать сборки](#-готовые-сборки) •
[Формат .urbexdb](#-совместимость-баз-urbexdb) •
[Сборка и тесты](#-локальная-сборка-и-тесты) •
[Структура](#-структура-репозитория)

</div>

---

## О проекте

**Urbex-T** — это автономный полевой тактический комплекс (Personal Digital Assistant), спроектированный для работы **без постоянного интернета и облачных серверов**. Все координаты, карты, схемы периметров, справочники, фотографии и частотные планы хранятся локально на устройстве и свободно переносятся между **Web**, **Android** и **Windows ПК** через единый формат базы `.urbexdb`.

---

## Ключевые возможности

<table>
  <tr>
    <td width="50%" valign="top">
      <h3>🗺️ Карта и тактические зоны</h3>
      <ul>
        <li>Спутниковые снимки с локальным дисковым кэшем тайлов и офлайн-векторная сетка.</li>
        <li>Координаты в форматах <code>DD</code>, <code>DMS</code> и <code>UTM</code>.</li>
        <li>Полигональные зоны периметра: расчёт площади и периметра, <strong>16 стилей границ</strong> и <strong>15 типов штриховки</strong>.</li>
        <li>Поиск по объектам, городам и прямым координатам.</li>
        <li>Режим <strong>OPSEC</strong> — скрытие точных координат на экране и в HUD-карточках.</li>
      </ul>
    </td>
    <td width="50%" valign="top">
      <h3>▣ Реестр объектов и архив</h3>
      <ul>
        <li><strong>96 тактических иконок</strong>, 12 категорий сооружений и <strong>16 состояний зданий</strong>.</li>
        <li>Оценка охраны, сложности доступа, этажности/глубины, факторов риска и пользовательских замеров.</li>
        <li>Прикрепление фотографий (файлы и Data URI) с встроенным просмотрщиком.</li>
        <li>Локальная <strong>База знаний</strong> с закрепляемыми инструкциями и <strong>Полевой архив</strong> файлов/заметок.</li>
      </ul>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>◎ Связь, радио и Mesh</h3>
      <ul>
        <li>Журнал пакетов Meshtastic с передачей координат и маяком <code>SOS</code>.</li>
        <li>Менеджер радиоканалов (PMR446, LPD, VHF/UHF, CTCSS/DCS).</li>
        <li>Генератор ключей шифрования и экспорт частотного плана в формат <strong>CHIRP CSV</strong>.</li>
      </ul>
    </td>
    <td width="50%" valign="top">
      <h3>⚡ Интерфейс полевого PDA</h3>
      <ul>
        <li>Тёмная контрастная палитра для работы в сумерках и на выездах.</li>
        <li>Плавные анимации переходов, каскадное появление карточек и тумблеры с эффектом электрических искр.</li>
        <li>Подключение и переключение нескольких локальных баз (секторов) в одной сессии.</li>
        <li>В версии для ПК — настройка масштаба интерфейса (<code>75%–160%</code>) и горячие клавиши <code>Ctrl +</code> / <code>Ctrl −</code> / <code>Ctrl 0</code>.</li>
      </ul>
    </td>
  </tr>
</table>

---

## Три платформы — единая база

| Платформа | Стек технологий | Особенности реализации | Каталог |
| :--- | :--- | :--- | :--- |
| **Web / PWA** | React 19, TypeScript, Vite, Tailwind CSS, Motion | Работа в браузере, интерактивный редактор зон и узлов на карте, локальное хранилище, поддержка 120–144 Гц | [`src/`](./src) |
| **Android** | Kotlin, Jetpack Compose, Material 3, Room, MapLibre | Нативное мобильное приложение, адаптивный GPS-контроллер, портретный и ландшафтный PDA-режим, выравнивание 16 KB | [`android/`](./android) |
| **Windows ПК** | C#, .NET 8, WPF | Нативный single-file `.exe`, прямой дисковый кэш тайлов, масштабирование интерфейса, плавный 60–144+ Гц рендеринг | [`desktop/`](./desktop) |

---

## Готовые сборки

Актуальные релизы автоматически собираются в **GitHub Actions** ([`.github/workflows/build-apk.yml`](./.github/workflows/build-apk.yml)) с проверкой SHA-256 и публикуются во вкладке **Releases**:

> **[📦 Открыть последний релиз Urbex-T (Android APK + Windows EXE)](https://github.com/Mindor4ik/Urbex-T/releases/latest)**

- **Android**: `Urbex-T-v1.0.x.apk` — подписанный release APK (API 35, 16 KB alignment).
- **Windows x64**: `Urbex-T-v1.0.x-win-x64.exe` — автономный исполняемый файл (не требует отдельной установки `.NET Runtime`).

---

## Совместимость баз `.urbexdb`

Формат `.urbexdb` позволяет без потерь переносить данные между браузером, смартфоном и ПК:

- **Нормализация и обратная совместимость**: импорт понимает файлы разных версий схемы, legacy-поля (например, `photoUri`, `zoneHatched`) и пересчитывает контрольную сумму при ручном редактировании JSON/комментариев.
- **Три стратегии слияния конфликтов**:
  - `keep_newer` — оставлять более свежую запись по `updatedAt`;
  - `skip_existing` — добавлять только отсутствующие объекты и статьи;
  - `overwrite` — перезаписывать совпадающие ID данными из импортируемого файла.
- **Мульти-базы (секторы)**: подключайте несколько локальных баз одновременно или импортируйте `.urbexdb` как отдельный сектор.

---

## Локальная сборка и тесты

<details>
<summary><b>🌐 Web-версия (Node.js / Vite)</b></summary>

```bash
npm install
npm run dev          # запуск dev-сервера на http://localhost:3000
npm run lint         # проверка типов TypeScript (tsc --noEmit)
npm run build        # production-сборка в dist/
npx tsx --test src/core/core.test.ts   # unit-тесты гео-математики, .urbexdb и радио
```

</details>

<details>
<summary><b>🖥️ Нативная версия для Windows (.NET 8 WPF)</b></summary>

Требуется Windows и [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0):

```bash
# Запуск unit-тестов общего C# ядра (UrbexT.Core)
dotnet run --project desktop/UrbexT.Tests/UrbexT.Tests.csproj -c Release

# Запуск настольного приложения
dotnet run --project desktop/UrbexT.Desktop/UrbexT.Desktop.csproj

# Сборка автономного single-file EXE
dotnet publish desktop/UrbexT.Desktop/UrbexT.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

</details>

<details>
<summary><b>📱 Нативная версия для Android (Gradle / JDK 17+)</b></summary>

Подробная инструкция находится в [`android/README.md`](./android/README.md):

```bash
cd android
./gradlew :core:testReleaseUnitTest :domain:testReleaseUnitTest
./gradlew :app:assembleDebug
```

</details>

---

## Структура репозитория

```text
Urbex-T/
├── src/                        # Веб-приложение (React 19 + TypeScript + Tailwind)
│   ├── core/                   # Гео-математика, кодек .urbexdb, радио, тесты
│   ├── domain/                 # Модели данных и бизнес-логика
│   └── features/               # Карта, объекты, база знаний, архив, mesh, настройки
├── android/                    # Нативный Android-клиент (Kotlin + Jetpack Compose + MapLibre)
│   ├── app/                    # Главная точка входа и навигация
│   ├── core/ & domain/ & data/ # Общая логика, Room БД, DataStore, GPS
│   └── feature-*/              # Модули экранов (map, objects, mesh, base, archive, settings)
├── desktop/                    # Нативная программа для Windows (.NET 8 + WPF)
│   ├── UrbexT.Core/            # Общее C# ядро: геометрия, .urbexdb, поиск, радио
│   ├── UrbexT.Desktop/         # WPF-интерфейс, карта MapCanvas, анимации и SparkSwitch
│   └── UrbexT.Tests/           # Набор unit-тестов C# ядра
└── .github/workflows/          # Автосборка Android APK, Windows EXE и публикация Releases
```

---

<div align="center">

<sub>Спроектировано для автономной работы в полевых условиях · <b>URBEX-T</b></sub>

</div>
