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
| `SetInformationJobObject` (версия 0.2) | Лимиты CPU и памяти для `devmode run` | learn.microsoft.com/windows/win32/api/jobapi2/nf-jobapi2-setinformationjobobject |

Вызовы объявлены через `LibraryImport` (генерация при компиляции, совместимо с Native AOT). Когда вызовов станет больше, их можно перевести на генератор Microsoft CsWin32.

## Известные ограничения

- Процессы других пользователей и защищённые процессы недоступны без прав администратора. DevMode их просто пропускает.
- Приостановка сама по себе не освобождает память. Поэтому после неё вызывается `EmptyWorkingSet`.
- EcoQoS полностью работает в Windows 11; в Windows 10 остаётся только низкий приоритет.
- Температуру процессора без драйвера ядра надёжно не прочитать; драйвер WinRing0, который использовали популярные мониторы, Defender с 2025 года помечает как уязвимый.
