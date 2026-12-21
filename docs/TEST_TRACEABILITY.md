# Трассировка: пункт аудита → регрессионный тест

Каждая проблема из аудита (приложение А в `ROADMAP.md`) закрыта автоматическим тестом, который падает, если проблема вернётся. Таблицу проверяет тест `TraceabilityTests`: у каждого из 22 пунктов есть хотя бы один тест, и каждый названный тест существует. Переименовали или удалили тест — тест таблицы покажет, какую строку исправить.

Тесты указаны как `Класс.Метод`. Проекты:

- **Core** — `FilesCollector.Core.Tests` (Core, Infrastructure, Extractors);
- **Presentation** — `FilesCollector.Presentation.Tests` (модели окон);
- **UI** — `FilesCollector.UiTests` (настоящие окна, `run-ui-tests.bat`, только Windows).

Core и Presentation запускает `run-tests.bat`.

| № | Проблема | Шаг | Регрессионные тесты |
|---:|---|---:|---|
| 1 | Второй экземпляр падает на старте из-за занятого лог-файла | 3 | Core: `FileLoggerProviderTests.Busy_daily_file_falls_back_to_a_file_of_this_process`, `FileLoggerProviderTests.Two_writers_never_share_one_file`, `SingleInstanceLockTests.Only_one_owner_at_a_time` |
| 2 | Цикл пересканирований; watcher реагирует на `.git`, `.vs`, `bin`, `obj` | 4 | Core: `InventoryChangeFilterTests.Changes_of_program_data_and_service_folders_are_ignored`, `InventoryMonitorTests.Version_control_and_visual_studio_folders_are_ignored`, `InventoryRefreshSchedulerTests.A_burst_of_changes_leads_to_one_refresh_after_it_ends` |
| 3 | Signatures C#: пропадают члены интерфейсов, `{` в атрибуте обрезает сигнатуру | 15 | Core: `CSharpSignatureExtractorTests.Interface_members_are_public_by_default_and_lose_their_default_bodies`, `CSharpSignatureExtractorTests.A_controller_keeps_its_attributes_and_default_values_whole` |
| 4 | Signatures JS/TS: `/*` в строке стирает файл, теряются импорты и методы | 16 | Core: `JavaScriptTypeScriptSignatureExtractorTests.Comment_markers_inside_strings_templates_and_regular_expressions_hide_nothing`, `JavaScriptTypeScriptSignatureExtractorTests.The_cases_of_the_audit_are_read_by_the_lexer`, `JavaScriptTypeScriptSignatureExtractorTests.Imports_and_exports_of_every_form_are_kept` |
| 5 | Signatures Python: многострочные `def`, методы оторваны от классов | 17 | Core: `PythonSignatureExtractorTests.The_cases_of_the_audit_are_fixed`, `PythonSignatureExtractorTests.Methods_are_nested_in_their_class_with_decorators_and_dunders` |
| 6 | Signatures JSON/YAML: комментарии в JSON, ключи элементов списков YAML | 18 | Core: `StructuredDataSignatureExtractorTests.A_tsconfig_with_comments_and_trailing_commas`, `StructuredDataSignatureExtractorTests.Json5_and_jsonc_are_read_without_warnings`, `StructuredDataSignatureExtractorTests.Yaml_sequences_nest_in_every_layout` |
| 7 | Недоступный файл обходит исключения | 5 | Core: `AuditCorrectnessTests.Item7_unavailable_files_in_excluded_places_stay_excluded` |
| 8 | Пересчёт плана в UI-потоке | 8 | Presentation: `PlanCalculationTests.The_plan_is_never_calculated_on_the_UI_thread`, `PlanCalculationTests.A_burst_of_changes_is_calculated_once_after_the_pause` |
| 9 | Полный обход раз в минуту; обход при смене пресета | 4, 19 | Core: `InventoryRefreshSchedulerTests.Periodic_refresh_is_off_by_default_and_runs_at_its_interval_when_on`; Presentation: `InventoryRefreshTests.Switching_to_a_preset_with_the_same_root_does_not_walk_the_disk`, `InventoryRefreshTests.New_presets_have_no_periodic_refresh` |
| 10 | Корень по умолчанию — родитель папки программы | 21 | Presentation: `FirstRunAndRootsTests.A_new_installation_opens_no_folder_and_shows_the_first_run_panel`, `FirstRunAndRootsTests.A_risky_folder_is_opened_only_after_the_user_agrees`; Core: `ScanRootProviderTests.Warnings_name_the_home_folder_the_folders_above_it_and_downloads` |
| 11 | Отчёт целиком в памяти; размер не перепроверяется | 5, 9 | Core: `LargeReportMemoryTests.A_report_larger_than_200_MB_is_created_with_bounded_memory`, `AuditCorrectnessTests.Item11_a_file_that_grew_beyond_the_limit_is_listed_not_read`, `AuditCorrectnessTests.Item11_a_file_exactly_at_the_limit_is_read` |
| 12 | Релизный ZIP захватывает `bin`/`obj` | 0 | Core: `PackagingScriptTests.Item12_the_package_takes_the_sources_without_build_output_or_ide_files` |
| 13 | Пример CI падает на теге `v1.0.0` | 0 | Core: `PackagingScriptTests.Item13_a_release_tag_with_v_is_a_valid_version` |
| 14 | Ссылки на файлы читаются при выключенном `Follow reparse points` | 5 | Core: `AuditCorrectnessTests.Item14_writer_does_not_read_a_file_link_unless_links_are_followed`, `AuditCorrectnessTests.Item14_file_links_are_recorded_by_the_inventory_and_listed_by_the_planner` |
| 15 | Пути, различающиеся регистром, валят отчёт | 5 | Core: `AuditCorrectnessTests.Item15_paths_that_differ_only_in_case_do_not_break_the_report` |
| 16 | Обратная кавычка в имени ломает Markdown | 5 | Core: `AuditCorrectnessTests.Item16_backticks_in_file_names_produce_valid_code_spans` |
| 17 | Запасная кодировка жёстко Windows-1251 | 5 | Core: `AuditCorrectnessTests.Item17_the_default_is_the_ansi_code_page_of_the_system`, `AuditCorrectnessTests.Item17_western_text_is_decoded_with_the_chosen_code_page`, `AuditCorrectnessTests.Item17_the_writer_uses_the_code_page_of_the_preset` |
| 18 | Подпапку программы можно выбрать корнем | 5 | Core: `ScanRootProviderTests.Program_folders_and_their_subfolders_cannot_be_roots`, `AuditCorrectnessTests.Item18_program_folders_inside_the_root_are_not_inventoried` |
| 19 | Расхождение размеров в индексе и манифесте | 5 | Core: `AuditCorrectnessTests.Item19_index_metadata_and_manifest_show_the_same_actual_size`, `AuditCorrectnessTests.Item19_listed_files_show_the_inventory_size_everywhere` |
| 20 | Диалог ввода имени не подхватывает тёмную тему | 23 | Presentation: `AccessibilityAndPackagingTests.Item20_the_name_dialog_takes_every_color_from_the_theme`; UI: `SmokeTests.The_russian_interface_and_the_dark_theme_are_shown_switch_back_to_english_and_the_report_stays_english` (измеряет яркость открытого диалога) |
| 21 | Вопрос «Save changes to preset» для префикса | 22 | Presentation: `RuleComfortTests.The_question_about_unsaved_prefix_changes_names_the_prefix_preset` |
| 22 | Один `.gitignore`, абсолютный путь | 12 | Core: `GitIgnoreLoaderTests.A_nested_gitignore_decides_before_the_one_of_the_root`, `GitIgnoreLoaderTests.A_chosen_file_applies_to_the_whole_root_and_is_resolved_from_the_root`, `GitIgnoreFilterTests.Patterns_are_relative_to_the_folder_that_contains_the_gitignore_file`; Presentation: `GitIgnoreAutomationTests.A_chosen_file_is_stored_relative_to_the_root` |

## Сценарии интерфейса (UI-тесты)

Сценарий шага 25 проходит в настоящих окнах (`FilesCollector.UiTests`):

| Тест | Что делает |
|---|---|
| `SmokeTests.The_main_window_opens_the_folder_searches_sets_a_rule_and_exports_a_report_the_clipboard_a_zip_and_a_pdf` | открывает тестовую папку из пресета, ищет `Order`, исключает файл из списка, создаёт отчёт, копирует его в буфер, делает ZIP и PDF, проверяет их содержимое и историю |
| `SmokeTests.The_quick_report_window_checks_every_line_and_saves_a_report_and_a_pdf_of_the_listed_files` | `Ctrl+R`, строки с ошибкой, `Create report` и `PDF` быстрого отчёта, `Esc` |
| `SmokeTests.The_russian_interface_and_the_dark_theme_are_shown_switch_back_to_english_and_the_report_stays_english` | русский интерфейс и тёмная тема, диалог ввода имени, английский отчёт, переключение языка кнопкой `EN`/`RU` на лету |
