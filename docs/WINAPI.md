# Win32 API, которые использует DevMode

| Функция | Зачем | Документация |
| --- | --- | --- |
| `OpenThread`, `SuspendThread`, `ResumeThread` | Приостановка и возобновление процесса по потокам | learn.microsoft.com/windows/win32/api/processthreadsapi/ |
| `K32EmptyWorkingSet` | Сброс рабочего набора спящего процесса | learn.microsoft.com/windows/win32/api/psapi/nf-psapi-emptyworkingset |
| `SetProcessInformation` + `ProcessPowerThrottling` | EcoQoS (режим эффективности) | learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-setprocessinformation |
| `CreateToolhelp32Snapshot`, `Process32FirstW/NextW` | Родительские PID для дерева процессов | learn.microsoft.com/windows/win32/api/tlhelp32/ |
| `GetForegroundWindow`, `GetWindowThreadProcessId` | Не трогать окно в фокусе | learn.microsoft.com/windows/win32/api/winuser/ |
| `GlobalMemoryStatusEx` | Сколько памяти свободно | learn.microsoft.com/windows/win32/api/sysinfoapi/nf-sysinfoapi-globalmemorystatusex |
| `PowerGetActiveScheme`, `PowerSetActiveScheme`, `PowerDuplicateScheme`, `PowerWriteAC/DCValueIndex` | Схема питания DevMode | learn.microsoft.com/windows/win32/api/powersetting/ |
| `CreateJobObjectW`, `SetInformationJobObject`, `AssignProcessToJobObject` | Лимиты CPU и памяти для `devmode run` | learn.microsoft.com/windows/win32/api/jobapi2/ |
| `GetSystemTimes`, `K32GetPerformanceInfo` | Загрузка CPU и выделенная память для замеров | learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-getsystemtimes |
| `PdhOpenQueryW`, `PdhAddEnglishCounterW`, `PdhGetFormattedCounterValue` | Температура зоны ACPI (`Thermal Zone Information`) | learn.microsoft.com/windows/win32/perfctrs/using-the-pdh-functions-to-consume-counter-data |
| `GetLastInputInfo` | Сколько нет ввода — для напоминания о перерыве | learn.microsoft.com/windows/win32/api/winuser/nf-winuser-getlastinputinfo |
| `RegisterHotKey` | Горячая клавиша в трее | learn.microsoft.com/windows/win32/api/winuser/nf-winuser-registerhotkey |
| `IsUserAnAdmin` | Есть ли права администратора для служб | learn.microsoft.com/windows/win32/api/shlobj_core/nf-shlobj_core-isuseranadmin |
| `ServiceController` (.NET) | Остановка и запуск служб | learn.microsoft.com/dotnet/api/system.serviceprocess.servicecontroller |
| Реестр `Explorer\StartupApproved` | Включение и отключение автозагрузки, как в диспетчере задач | — |

Вызовы объявлены через `LibraryImport` (генерация при компиляции, совместимо с Native AOT). Когда вызовов станет больше, их можно перевести на генератор Microsoft CsWin32.

## Известные ограничения

- Процессы других пользователей и защищённые процессы недоступны без прав администратора. DevMode их просто пропускает.
- Приостановка сама по себе не освобождает память. Поэтому после неё вызывается `EmptyWorkingSet`.
- `devmode run --mem` — жёсткий лимит: если сборке не хватит памяти, она упадёт с ошибкой выделения. Начинай без `--mem` или с запасом.
- EcoQoS полностью работает в Windows 11; в Windows 10 остаётся только низкий приоритет.
- Температуру процессора без драйвера ядра надёжно не прочитать; драйвер WinRing0, который использовали популярные мониторы, Defender с 2025 года помечает как уязвимый.
