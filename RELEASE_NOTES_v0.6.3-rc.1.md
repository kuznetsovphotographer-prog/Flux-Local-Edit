# Local Edit 0.6.3 RC 1

**Только Windows x64 с NVIDIA RTX.** Нужны Photoshop 25.0 или новее и Creative Cloud Desktop. Это тестовая сборка, стабильным релизом остаётся 0.4.0.

**[Скачать LocalEditSetup.exe](https://github.com/kuznetsovphotographer-prog/Flux-Local-Edit/releases/download/v0.6.3-rc.1/LocalEditSetup.exe)** · [Пошаговая инструкция и диагностика](https://github.com/kuznetsovphotographer-prog/Flux-Local-Edit/blob/v0.6.3-rc.1/docs/INSTALLATION_0.6.3_RU.md)

## Один установщик вместо отдельных загрузок

Закройте Photoshop, запустите EXE двойным щелчком и нажмите **Установить**. Он настроит ComfyUI, скачает недостающие файлы выбранных моделей и предложит подтвердить установку панели через Adobe. Qwen выбран по умолчанию. FLUX.1 Fill и FLUX 3 доступны в Local Edit, FLUX.2 Klein ставится отдельной панелью. Для некоторых файлов FLUX нужно принять условия Hugging Face и выбрать скачанный файл.

<img src="https://raw.githubusercontent.com/kuznetsovphotographer-prog/Flux-Local-Edit/main/docs/assets/install/local-edit-windows-installer.png" alt="Окно установщика Local Edit для Windows" width="740">

## Докачка моделей из Photoshop

**Download model** появляется рядом с названием модели, когда работающий ComfyUI сообщает, что ей не хватает файлов. Кнопка открывает EXE в режиме докачки только этой модели; панель и ComfyUI повторно не устанавливаются.

<img src="https://raw.githubusercontent.com/kuznetsovphotographer-prog/Flux-Local-Edit/main/docs/assets/install/local-edit-download-model.png" alt="Кнопка Download model рядом с FLUX.1 Fill" width="470">

*На скриншоте показано расположение кнопки в режиме отладки. При обычной работе с `ComfyUI offline` она скрыта.*

Отдельный CCX ставит только панель. Для полной установки и работы кнопки докачки один раз запустите EXE. Установщик не подписан. Веса в релиз не входят; применяются условия авторов моделей. Проверены сборка, контрольные суммы и сценарии докачки в автотестах. Полная установка с нуля и запуск кнопки из живого Photoshop ещё проверяются.
