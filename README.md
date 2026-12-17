<p align="center">
  <img src="docs/soundstream.svg" width="68" height="68" alt="">
</p>

<h1 align="center">SoundStream</h1>

<p align="center">
  Звук выбранного приложения, файлы с саундпада и твой голос в одном микрофоне.<br>
  Mix audio from a selected app, soundboard clips and your voice through one microphone.
</p>

<p align="center">
  <strong>Windows 10 x64</strong> &nbsp;·&nbsp; <strong>Windows 11 x64</strong> &nbsp;·&nbsp; <strong>v1.6.0</strong> &nbsp;·&nbsp; <a href="LICENSE">SoundStream License 1.0</a>
</p>

<p align="center">
  <a href="https://github.com/step1ight/SoundStream/releases/download/v1.6.0/SoundStream-Setup.exe"><strong>↓ Скачать установщик / Download installer</strong></a>
  &nbsp; · &nbsp;
  <a href="https://github.com/step1ight/SoundStream/releases/tag/v1.6.0">Файлы релиза / Release files</a>
</p>

---

<details name="soundstream-language">
<summary><strong>English</strong> &nbsp;·&nbsp; Setup, controls and compatibility</summary>

### Send audio from an app to your microphone

Select a browser, media player, game or another app in SoundStream. Everything the app plays can go to your microphone, including music, video audio, game effects and notifications. You still hear the audio through your headphones. To share the mix with your voice, select the same microphone in your game, voice chat or recording app.

![SoundStream mixing audio from Google Chrome with a USB headset microphone](docs/window-en.png)

### Get started

1. Download [SoundStream-Setup.exe](https://github.com/step1ight/SoundStream/releases/download/v1.6.0/SoundStream-Setup.exe), run it and choose a folder. The package includes the app and its Windows audio effect.
2. Open **Settings** with the gear icon. Choose **EU** for English or **RU** for Russian. Use **?** in the same window for help.
3. Under **Voice**, leave **Auto** selected to follow the Windows default microphone or choose a specific input.
4. Finish any important recordings or voice sessions. Click **Connect effect** and approve the administrator prompt. Windows audio will pause for a few seconds. If the effect is already connected, skip this step.
5. Start playing audio in the app you want to share. In SoundStream, choose **App** and select it from the list. If it’s missing, click the refresh icon. Try **Auto** at **100%** for quiet sources. Use **Check levels** for a preview, then **End test** and **Start streaming**.
6. Select the same microphone in your game, chat or recorder. Make a short local test recording before sharing audio with others.

### Updates

SoundStream checks GitHub for stable releases at startup and every six hours while open. When a newer version is available, a download icon appears at the top of the main window. Use **Settings → Updates** to check manually or turn off automatic checks.

Click **Download update**. SoundStream checks the installer size, SHA-256 and version. Stop streaming, monitoring and playing clips, then click **Update and restart**. Your settings, shortcuts and sound library stay in place.

If your copy has no Updates section, close SoundStream, run the [latest installer](https://github.com/step1ight/SoundStream/releases/latest/download/SoundStream-Setup.exe) and click **Update**.

### Windows 10 and 11

**SoundStream 1.6.0 supports Windows 10 x64 and Windows 11 x64.**

On Windows 10, capturing a single app requires version 2004 (build 19041) or later. At startup, SoundStream briefly opens a capture stream for its own process. It closes the stream without reading samples, opening the microphone or transmitting audio. A successful check means Windows accepted the request. Individual apps or drivers may still block capture.

- Open **Settings** to see your Windows build and the test result. Use **Refresh** in the main window to test again.
- When app capture is unavailable, select **Soundboard only** for local clips or choose **All audio** yourself. SoundStream never switches to all desktop audio automatically. On Windows N, audio files may require the Media Feature Pack.
- To test, play audio in a browser, select that browser, then check levels. Connect the effect, start streaming and make a short local recording with the selected microphone. Verify a soundboard clip separately. If a step fails, include the build, status or error code and the step in your report.

**Compatibility.** SoundStream uses its own unsigned Windows audio effect. Windows or your audio driver may prevent it from loading. Support varies by microphone and capture mode. Keep Windows security enabled.

### Choose what goes into the microphone

| Source | Audio sent to the mix |
| --- | --- |
| **App** | Audio from the selected process and its children. Browser capture usually includes all tabs. Use a separate browser for voice chat to avoid echo. |
| **All audio** | Everything playing on the selected output, including notifications, game sounds and other players’ voices. |
| **Soundboard only** | Local soundboard clips and your voice if enabled. Select this option in the app list. |

Add **MP3, WAV or M4A** files to **Library**. Assign a shortcut to each clip or drag files onto the first four pads. Keep the original files in place. The library stores their paths.

**To microphone** adjusts the source in the mix. **Voice volume** adjusts the voice. **Headphones** and **Files to microphone** control local and streamed clips separately. When **All audio** already captures the soundboard output, clips follow the shared output level to prevent double playback.

**Privacy.** Other apps listening to the same processed input may hear the mix. The voice switch only mutes your voice while streaming. Stopping the stream restores normal microphone audio. Use your headset’s mute button when you need the microphone muted in every app.

### Shortcuts

| Default | During a level check or stream |
| --- | --- |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>M</kbd> | Mute or unmute the selected source |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>0</kbd> | Stop the current clip |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>End</kbd> | Stop the stream or level check |

Open **Settings** to assign shortcuts for 13 actions, change the volume step or keep SoundStream on top. **Start or stop streaming** has no shortcut until you assign one. Click **Assign**, press the keys and choose **Save**. Use **×** to clear a binding. Shortcuts work while other apps have focus.

<details>
<summary>Show the settings window</summary>

![English settings with the language selector, help and keyboard shortcuts](docs/settings-en.png)

</details>

<details>
<summary>Music is missing in a game, Discord or a recording</summary>

- Check that the microphone matches the one selected in SoundStream. For Discord, click the Discord icon **in SoundStream** and choose **Check input** during a voice session. This checks which input the desktop client is using. It does not change Discord settings or confirm what other people hear.
- In Discord, try **Voice & Video → Input Profile → Custom**. Turn **Bypass System Audio Input Processing** off and set noise suppression to **None**. With headphones, try disabling echo cancellation and automatic gain control. More background noise may come through. Rejoin the voice channel after changing settings.
- Check microphone permissions and audio enhancements in Windows. Close apps that hold exclusive access. If the effect assignment was reset, use **Repair**. If the driver has no compatible free effect slot, try another input.
- Apps that request raw audio can bypass the effect. The effect responded on a BlackShark V3 X in Default, Communications and GameChat modes. Speech and RAW did not respond in that test. A level meter alone cannot confirm end-to-end delivery.
- To remove the effect, stop streaming and use **Disconnect effect**. To uninstall SoundStream, close it and open **Apps & features** on Windows 10 or **Installed apps** on Windows 11. Your sound files and profile in `%LOCALAPPDATA%\SoundStream` are preserved.

</details>

<details>
<summary>Build, tests and audio architecture</summary>

Use Windows 10 or 11 x64 with .NET Framework 4.8. Run PowerShell in the repository root.

```powershell
.\build.ps1 -Tests
.\build\Tests.exe qa
```

The installer is written to `build\SoundStream-Setup.exe`. The app uses WPF, WASAPI process loopback and Media Foundation. The standard build embeds `native/SoundStream.dll`. To rebuild the native effect from source, use Zig 0.13.0 and Windows SDK 10.0.26100.0.

```powershell
.\native\build.ps1 -Zig zig
.\native\test.ps1 -Zig zig
.\build.ps1 -Tests
.\build\Tests.exe qa
```

The default tests run offline. To also verify the installer from the latest public release without running it, use `.\build\Tests.exe qa live-update`.

For an official release, add the SHA-256 values of the previously published app and installer to `Previous` in `installer/Install.cs`. Use the original binaries because rebuilding can change their hashes. Tag the new version `vX.Y.Z`, upload `SoundStream-Setup.exe` to the draft and verify its GitHub digest before publishing it as the latest stable release.

The QA suite uses a temporary profile, off-screen windows and a silent process. It briefly reserves and releases an extended function-key combination. It does not install an effect. To check an already configured input, close SoundStream and run `SoundStream.exe --test-input <GUID>` with the 32-digit endpoint GUID without hyphens. This opens the microphone briefly without recording voice or playing a test tone.

The native Audio Processing Object (APO) mixes voice with 48 kHz mono audio from a ring buffer in `%ProgramFiles%\SoundStream Audio\Data-<id>\audio.bin`. It holds about 0.34 seconds of added audio. Normal shutdown clears it. A crash can leave the most recent fragment on disk. The effect passes the microphone through unchanged when updates stop for over 250 ms.

</details>

### License

**Original author of SoundStream — [step1ight](https://github.com/step1ight)** · [Original project](https://github.com/step1ight/SoundStream)

SoundStream 1.6.0 is available under the [SoundStream License 1.0](LICENSE). You can read it offline in the installer or in **Settings → ? → License**.

- Use SoundStream free of charge, including for work and monetized streams. You can study, build and modify the code.
- Share copies free of charge with the license and copyright notices intact. In modified versions, credit **step1ight** as the original author and include the project link. Identify unofficial builds and who changed them.
- Only **step1ight** or a person or organization with separate written permission from step1ight may sell the software or modifications. This includes paid bundles and subscriptions. Permission is specific to its recipient and cannot be transferred.

Earlier grants remain valid. SoundStream 1.4.0 was released under [GPL-3.0-only](docs/licenses/GPL-3.0-only.txt). That license continues to apply to copies and code obtained under it.

[Source code for SoundStream 1.6.0 and its installer](https://github.com/step1ight/SoundStream/releases/download/v1.6.0/SoundStream-source.zip)

</details>

<details name="soundstream-language" open>
<summary><strong>Русский</strong> &nbsp;·&nbsp; Установка, управление и совместимость</summary>

### Как передать звук приложения в микрофон

Выбери в SoundStream браузер, плеер, игру или другую программу. В микрофон попадёт весь звук, который она воспроизводит, включая музыку, звук из видео, игровые эффекты и уведомления. В наушниках ты продолжишь слышать всё как обычно. Чтобы передать этот звук вместе с голосом, выбери тот же микрофон в игре, голосовом чате или программе записи.

![Главное окно SoundStream с браузером и микрофоном USB-гарнитуры](docs/window.png)

### Первый запуск

1. Скачай [SoundStream-Setup.exe](https://github.com/step1ight/SoundStream/releases/download/v1.6.0/SoundStream-Setup.exe), запусти его и выбери папку. Программа и аудиоэффект Windows входят в установщик.
2. Открой **Настройки** по шестерёнке. Выбери **RU** для русского или **EU** для английского. Значок **?** в этом же окне открывает справку.
3. В блоке **Голос** оставь **Авто**, чтобы использовать микрофон Windows по умолчанию, или выбери конкретный вход.
4. Заверши важные записи и голосовые сеансы. Нажми **Подключить эффект** и подтверди запрос администратора. Звук во всех приложениях прервётся на несколько секунд. Если эффект уже подключён, пропусти этот шаг.
5. Включи звук в нужной программе. В SoundStream открой вкладку **Приложение** и выбери эту программу из списка. Если её нет, нажми значок с круговыми стрелками. Для тихого источника начни с **Авто** и **100%**. Нажми **Проверить**, посмотри на шкалы, затем выбери **Завершить проверку** и **Начать передачу**.
6. В игре, голосовом чате или программе записи выбери тот же микрофон. Перед передачей другим людям сделай короткую пробную запись.

### Обновления

При запуске и каждые шесть часов работы SoundStream проверяет стабильные релизы на GitHub. Если вышла новая версия, вверху главного окна появится значок скачивания. В разделе **Настройки → Обновления** можно запустить проверку вручную или отключить автопроверку.

Нажми **Скачать обновление**. SoundStream сверит размер, SHA-256 и версию установщика. Останови передачу, проверку звука и воспроизведение файлов, затем нажми **Обновить и перезапустить**. Настройки, горячие клавиши и библиотека звуков сохранятся.

Если раздела «Обновления» ещё нет, закрой SoundStream, запусти [свежий установщик](https://github.com/step1ight/SoundStream/releases/latest/download/SoundStream-Setup.exe) и нажми **Обновить**.

### Windows 10 и 11

**SoundStream 1.6.0 поддерживает Windows 10 x64 и Windows 11 x64.**

В Windows 10 захват звука отдельного приложения доступен начиная с версии 2004 (сборка 19041). При запуске SoundStream открывает поток захвата для собственного процесса и сразу закрывает его. Во время проверки программа не читает аудиоданные, не включает микрофон и ничего не передаёт. Успешная проверка означает, что Windows разрешила открыть поток. Отдельные приложения и драйверы могут ограничивать захват.

- В **Настройках** видны сборка Windows и результат. Чтобы повторить проверку, нажми **Обновить** в главном окне.
- Если захват приложения недоступен, выбери **Только саундпад** для звуковых файлов или вручную включи **Весь звук**. Автоматически на весь звук программа не переключается. В Windows N для воспроизведения файлов может понадобиться Media Feature Pack.
- Для проверки включи звук в браузере, выбери этот браузер и проверь уровни. Подключи эффект, начни передачу и сделай короткую локальную запись с выбранного микрофона. Отдельно проверь файл с саундпада. Если что-то не заработало, укажи сборку, статус или код ошибки и шаг, на котором возникла проблема.

**Совместимость.** SoundStream использует собственный неподписанный аудиоэффект Windows. Система или драйвер могут заблокировать его загрузку. Работа зависит от микрофона и режима захвата. Оставь защиту Windows включённой.

### Что попадёт в микрофон

| Источник | Что будет слышно |
| --- | --- |
| **Приложение** | Звук выбранной программы и её дочерних процессов. У браузера обычно слышны все вкладки. Если голосовой чат тоже работает в браузере, открой музыку в другом браузере, чтобы избежать эха. |
| **Весь звук** | Всё, что играет на выбранном выходе, включая уведомления, звуки игры и голоса других игроков. |
| **Только саундпад** | Файлы из библиотеки и твой голос, если он включён. Этот вариант находится в списке приложений. |

В **Библиотеку** можно добавить **MP3, WAV и M4A**. Назначь каждому звуку клавиши или перетащи файлы на первые четыре кнопки. Библиотека хранит пути к файлам, поэтому оставь оригиналы на диске.

Ползунок **В микрофон** регулирует звук источника, **Громкость голоса** управляет голосом. Для файлов есть отдельные регуляторы **В наушниках** и **Файлы в микрофоне**. Если в режиме **Весь звук** уже выбран выход саундпада, файлы попадают в общий звук устройства и отдельный ползунок передачи отключается.

**Приватность.** Микс могут слышать все приложения, использующие этот вход с обработкой. Переключатель голоса действует только во время передачи. После остановки микрофон снова передаёт голос. Для отключения микрофона во всех приложениях используй аппаратную кнопку гарнитуры.

### Горячие клавиши

| По умолчанию | Во время проверки или передачи |
| --- | --- |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>M</kbd> | Включить или заглушить выбранный источник |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>0</kbd> | Остановить файл |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>End</kbd> | Завершить передачу или проверку |

В **Настройках** можно назначить клавиши для 13 действий, выбрать шаг громкости или закрепить программу поверх окон. У запуска передачи по умолчанию нет сочетания. Нажми **Назначить**, введи сочетание и нажми **Сохранить**. Кнопка **×** удаляет привязку. Сочетания работают и в других окнах.

<details>
<summary>Показать окно настроек</summary>

![Настройки с переключателем языка, справкой и горячими клавишами](docs/settings.png)

</details>

<details>
<summary>Если музыку не слышно в игре, Discord или записи</summary>

- Проверь, что в программе выбран тот же микрофон, что и в SoundStream. Во время голосового сеанса нажми значок Discord в SoundStream и выбери **Проверить вход**. Проверка показывает, какой вход использует настольный Discord. Она не меняет настройки и не подтверждает, что музыку слышат собеседники.
- В Discord открой **Голос и видео → Профиль ввода → Пользовательский**. Выключи переключатель **Отключить системную обработку входящего звука**. Для шумоподавления выбери **Нет**. В наушниках попробуй отключить эхоподавление и автоматическое усиление. Фоновый шум может стать заметнее. Переподключись к каналу.
- Проверь доступ к микрофону и улучшения звука в Windows. Закрой программы с монопольным доступом к входу. Если привязка эффекта сбросилась, нажми **Восстановить**. Если драйверу не хватает свободного места для эффекта, попробуй другой вход.
- Программы, запрашивающие необработанный звук, могут обходить эффект. При проверке на BlackShark V3 X эффект ответил в режимах Default, Communications и GameChat. В режимах Speech и RAW отклика не было. Показания шкалы в SoundStream сами по себе не гарантируют передачу в конкретной программе.
- Чтобы убрать эффект, останови передачу и нажми **Отключить эффект**. Для удаления закрой SoundStream и открой **Приложения и возможности** в Windows 10 или **Установленные приложения** в Windows 11. Звуки и профиль в `%LOCALAPPDATA%\SoundStream` сохранятся.

</details>

<details>
<summary>Сборка, тесты и обработка звука</summary>

Для сборки нужна Windows 10 или 11 x64 с .NET Framework 4.8. Открой PowerShell в корне проекта.

```powershell
.\build.ps1 -Tests
.\build\Tests.exe qa
```

Установщик появится в `build\SoundStream-Setup.exe`. В программе используются WPF, захват звука процессов через WASAPI и Media Foundation. При обычной сборке в приложение встраивается `native/SoundStream.dll`. Чтобы пересобрать эффект из исходников, используй Zig 0.13.0 и Windows SDK 10.0.26100.0.

```powershell
.\native\build.ps1 -Zig zig
.\native\test.ps1 -Zig zig
.\build.ps1 -Tests
.\build\Tests.exe qa
```

Обычные тесты работают без интернета. Команда `.\build\Tests.exe qa live-update` дополнительно скачивает и проверяет установщик из последнего публичного релиза без его запуска.

Перед выпуском официального обновления добавь в `Previous` в файле `installer/Install.cs` значения SHA-256 приложения и установщика из предыдущего релиза. Бери исходные файлы релиза, при повторной сборке хеши могут измениться. Создай тег `vX.Y.Z`, загрузи `SoundStream-Setup.exe` в черновик и сверь SHA-256 на GitHub перед публикацией стабильного релиза с отметкой Latest.

Тесты используют временный профиль, окна вне экрана и беззвучный процесс. Одна проверка кратковременно регистрирует и освобождает сочетание с функциональной клавишей. Тесты не устанавливают эффект. Для проверки уже настроенного входа закрой SoundStream и запусти `SoundStream.exe --test-input <GUID>`, указав 32 символа идентификатора входа без дефисов. Программа ненадолго откроет микрофон без записи голоса и воспроизведения тестового сигнала.

Аудиоэффект Windows (APO) смешивает голос с моносигналом 48 кГц из кольцевого буфера `%ProgramFiles%\SoundStream Audio\Data-<id>\audio.bin`. В нём помещается около 0,34 секунды добавляемого звука. При штатной остановке буфер очищается. После сбоя в файле может остаться последний фрагмент. Если обновлений нет более 250 мс, эффект пропускает голос без изменений.

</details>

### Лицензия

**Автор оригинальной программы SoundStream — [step1ight](https://github.com/step1ight)** · [Исходный проект](https://github.com/step1ight/SoundStream)

На SoundStream 1.6.0 действует [лицензия SoundStream 1.0](LICENSE). Её можно прочитать без интернета в установщике или в приложении через **Настройки → ? → Лицензия**.

- Пользуйся программой бесплатно, в том числе для работы и стримов с монетизацией. Можно изучать, собирать и изменять код.
- Бесплатно распространяй копии с лицензией и сведениями об авторских правах. В модификациях обязательно укажи **step1ight** как автора оригинала и сохрани ссылку на проект. Отметь, что сборка неофициальная, и укажи, кто её изменил.
- Продавать программу и её модификации может только **step1ight** либо конкретный человек или организация с его отдельным письменным разрешением. Это касается в том числе платных комплектов и подписок. Передавать разрешение другим нельзя.

Ранее выданные права сохраняются. SoundStream 1.4.0 вышел под [GPL-3.0-only](docs/licenses/GPL-3.0-only.txt). Эта лицензия продолжает действовать для полученных по ней копий и кода.

[Исходный код приложения и установщика 1.6.0](https://github.com/step1ight/SoundStream/releases/download/v1.6.0/SoundStream-source.zip)

</details>

