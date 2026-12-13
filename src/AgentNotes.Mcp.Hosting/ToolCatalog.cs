using System.Text.Json;
using ModelContextProtocol.Protocol;
using Tool = ModelContextProtocol.Protocol.Tool;

/// <summary>Каталог MCP-тулов.</summary>
public static class ToolCatalog
{
    private static JsonElement Schema(object schema) => JsonSerializer.SerializeToElement(schema);

    public static List<Tool> Build()
    {
        List<Tool> tools =
        [
        new()
        {
            Name = "memory_health",
            Description = "Быстрый health-check памяти: размер hot-context, обязательные секции, предупреждения по бюджету и рекомендации по compaction. Резолв scope: active_scope (если передан) → workspace-scope-map-v1 (по workspace_path) → опционально current: в секции active-scope (легаси) → иначе встроенный fallback (door-to-singularity).",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    workspace_path = new { type = "string", description = "Каталог workspace." },
                    active_scope = new { type = "string", description = "Опционально: door-to-singularity | portal | harvester | imc | mixed (алиасы: dts, cp; ptl→portal; hrv→harvester; legacy: current-projects)." }
                },
                required = new[] { "workspace_path" }
            })
        },
        new()
        {
            Name = "route_context",
            Description = "Подобрать релевантные секции из agent-notes.md по запросу и собрать компактный context-пакет (router-first). Не индексирует файлы knowledge/ — концепты KB подгружать отдельно через kb_get или recall_knowledge. Резолв scope: active_scope (если передан) → workspace-scope-map-v1 (по workspace_path) → опционально current: в секции active-scope (легаси) → иначе встроенный fallback (door-to-singularity).",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    workspace_path = new { type = "string", description = "Каталог workspace." },
                    query = new { type = "string", description = "Поисковый запрос или задача для маршрутизации контекста." },
                    active_scope = new { type = "string", description = "Опционально: door-to-singularity | portal | harvester | imc | mixed (алиасы: dts, cp; ptl→portal; hrv→harvester; legacy: current-projects)." },
                    max_sections = new { type = "integer", description = "Максимум секций в ответе (по умолчанию 5)." },
                    max_chars = new { type = "integer", description = "Бюджет символов для assembled_context (по умолчанию 12000)." }
                },
                required = new[] { "workspace_path", "query" }
            })
        },
        new()
        {
            Name = "write_agent_notes",
            Description = "Записать заметки агента (полная замена файла). Путь hot-файла: primary knowledge root из --config → {корень}/agent-notes.md; иначе workspace_path/.cascade-ide/agent-notes.md. ВНИМАНИЕ: перезаписывает файл целиком; для добавления блока без риска стереть остальное используйте append_agent_notes.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    workspace_path = new { type = "string", description = "Каталог workspace (например корень проекта в Cursor). Нужен для резолва scope; hot-файл — из --config (primary root) или workspace_path/.cascade-ide/agent-notes.md." },
                    content = new { type = "string", description = "Полное содержимое заметок (перезаписывает файл целиком)." }
                },
                required = new[] { "workspace_path", "content" }
            })
        },
        new()
        {
            Name = "append_agent_notes",
            Description = "Добавить блок в конец заметок агента без перезаписи файла. Путь hot-файла: primary knowledge root из --config → {корень}/agent-notes.md; иначе workspace_path/.cascade-ide/agent-notes.md.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    workspace_path = new { type = "string", description = "Каталог workspace (тот же, что при read/write)." },
                    content = new { type = "string", description = "Текст блока для добавления в конец файла (перед ним добавляется перевод строки, если нужно)." }
                },
                required = new[] { "workspace_path", "content" }
            })
        },
        new()
        {
            Name = "read_agent_notes",
            Description = "По умолчанию — тот же hot slice, что read_hot_context (L0 + scope), не весь agent-notes.md. full=true — весь файл (только diff/миграция). section_id — одна секция. Путь hot-файла: primary knowledge root из --config.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    workspace_path = new { type = "string", description = "Каталог workspace (тот же, что при записи)." },
                    active_scope = new { type = "string", description = "Опционально, как у read_hot_context." },
                    section_id = new { type = "string", description = "Опционально: одна секция по id." },
                    full = new { type = "boolean", description = "true — весь agent-notes.md (редко; риск переполнения контекста)." }
                },
                required = new[] { "workspace_path" }
            })
        },
        new()
        {
            Name = "read_hot_context",
            Description = "Прочитать только горячий контекст (L0/L1) без загрузки архивного хвоста. Резолв scope: active_scope (если передан) → workspace-scope-map-v1 (по workspace_path) → опционально current: в секции active-scope (легаси) → иначе встроенный fallback (door-to-singularity).",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    workspace_path = new { type = "string", description = "Каталог workspace." },
                    active_scope = new { type = "string", description = "Опционально: door-to-singularity | portal | harvester | imc | mixed (алиасы: dts, cp; ptl→portal; hrv→harvester; legacy: current-projects)." }
                },
                required = new[] { "workspace_path" }
            })
        },
        new()
        {
            Name = "upsert_agent_notes_section",
            Description = "Точечно вставить/обновить секцию заметок по section_id без полной перезаписи файла. Секция оформляется маркерами <!-- section:ID --> ... <!-- /section:ID -->. При дублях/unclosed/orphan close — REJECTED (без silent append). Путь hot-файла — как у read_agent_notes.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    workspace_path = new { type = "string", description = "Каталог workspace (тот же, что при read/write)." },
                    section_id = new { type = "string", description = "Стабильный ID секции (латиница/цифры/._-)." },
                    content = new { type = "string", description = "Новое содержимое секции." }
                },
                required = new[] { "workspace_path", "section_id", "content" }
            })
        },
        new()
        {
            Name = "delete_agent_notes_section",
            Description = "Удалить секцию заметок по section_id (блок между <!-- section:ID --> и <!-- /section:ID -->). Если секции нет — NO_CHANGES. Путь hot-файла — как у read_agent_notes; перед удалением сохраняется ревизия.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    workspace_path = new { type = "string", description = "Каталог workspace (тот же, что при read/write)." },
                    section_id = new { type = "string", description = "ID секции для удаления (A-Za-z0-9._-)." }
                },
                required = new[] { "workspace_path", "section_id" }
            })
        },
        new()
        {
            Name = "list_agent_notes_revisions",
            Description = "LEGACY (ADR-027): список ревизий из .revisions/. Новые записи больше не создают ревизий — история в git (git log --follow). Существующие .revisions остаются читаемыми.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    workspace_path = new { type = "string", description = "Каталог workspace (тот же, что при read/write)." },
                    limit = new { type = "integer", description = "Максимум ревизий в ответе (по умолчанию 20)." }
                },
                required = new[] { "workspace_path" }
            })
        },
        new()
        {
            Name = "rollback_agent_notes",
            Description = "LEGACY (ADR-027): откатить заметки к ревизии из .revisions/. Новые ревизии не создаются — для свежей истории используй git (git log --follow agent-notes.md + git checkout <commit> -- agent-notes.md).",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    workspace_path = new { type = "string", description = "Каталог workspace (тот же, что при read/write)." },
                    revision_file = new { type = "string", description = "Имя файла ревизии из list_agent_notes_revisions (опционально)." }
                },
                required = new[] { "workspace_path" }
            })
        },
        new()
        {
            Name = "search_agent_notes",
            Description = "HOT ONLY — grep agent-notes.md (L0/L1 session notes). Not corpus KB — use recall_knowledge for topics/playbooks/incidents. workspace_path optional when primary root from --config.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    workspace_path = new { type = "string", description = "Каталог workspace. Опционально при primary root из --config." },
                    query = new { type = "string", description = "Подстрока для поиска (case-insensitive)." },
                    head_limit = new { type = "integer", description = "Сколько совпадений вернуть (по умолчанию 20)." }
                },
                required = new[] { "query" }
            })
        },
        new()
        {
            Name = "extract_from_archive",
            Description = "Точечное извлечение фактов из архивной ревизии без чтения всего файла.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    workspace_path = new { type = "string", description = "Каталог workspace." },
                    query = new { type = "string", description = "Подстрока для поиска в архивной ревизии." },
                    revision_file = new { type = "string", description = "Имя ревизии. Если не задано — берется последняя." },
                    head_limit = new { type = "integer", description = "Сколько совпадений вернуть (по умолчанию 10)." },
                    context_lines = new { type = "integer", description = "Контекст строк вокруг совпадения (по умолчанию 2)." }
                },
                required = new[] { "workspace_path", "query" }
            })
        },
        new()
        {
            Name = "compact_hot_context",
            Description = "Ужать hot-context: удалить дубли секций, нормализовать формат. По умолчанию preview, apply=true для записи.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    workspace_path = new { type = "string", description = "Каталог workspace." },
                    apply = new { type = "boolean", description = "true — применить изменения, false — только превью." }
                },
                required = new[] { "workspace_path" }
            })
        },
        new()
        {
            Name = "validate_sections",
            Description = "Проверить <!-- section:id --> разметку: ids, дубли, unclosed/orphan. Hot: workspace_path. Knowledge: file_path (+ knowledge_path|knowledge_root_id).",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    workspace_path = new { type = "string", description = "Hot agent-notes (если нет file_path)." },
                    knowledge_path = new { type = "string", description = "Корень knowledge (опционально)." },
                    knowledge_root_id = new { type = "string", description = "id корня из --config (опционально)." },
                    file_path = new { type = "string", description = "Относительный путь в knowledge/." }
                }
            })
        },
        new()
        {
            Name = "normalize_sections",
            Description = "Починить разметку секций: дубли → keep last, убрать orphan/unclosed маркеры, канон блоков. По умолчанию preview; apply=true пишет. Hot: workspace_path. Knowledge: file_path.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    workspace_path = new { type = "string", description = "Hot agent-notes (если нет file_path)." },
                    knowledge_path = new { type = "string", description = "Корень knowledge (опционально)." },
                    knowledge_root_id = new { type = "string", description = "id корня из --config (опционально)." },
                    file_path = new { type = "string", description = "Относительный путь в knowledge/." },
                    apply = new { type = "boolean", description = "true — записать, false — превью JSON." }
                }
            })
        },
        new()
        {
            Name = "kb_add",
            Description = "Создать новую сущность (концепт OKF) в графе KB: type, title, произвольные поля fields (в YAML frontmatter) и опциональное body. Путь задаётся через path, dir (+ slug) или берётся из Template с path_pattern. Сериализация через OKF AST + автокоммит в git (ADR-027).",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    type = new { type = "string", description = "Тип концепта OKF (напр. Project | Idea | ADR | Runbook | Checklist | Map | Readme | Note | KB)." },
                    title = new { type = "string", description = "Заголовок концепта." },
                    description = new { type = "string", description = "Краткое описание." },
                    status = new { type = "string", description = "OKF-статус карточки: draft (default) | stable | deprecated." },
                    tags = new { type = "array", items = new { type = "string" }, description = "Теги OKF." },
                    fields = new { type = "object", description = "Произвольные поля frontmatter профиля (напр. project, parent, state, scope, contour, goals, non_goals, links, ...)." },
                    body = new { type = "string", description = "Опциональный Markdown-текст ниже frontmatter." },
                    path = new { type = "string", description = "Явный относительный путь внутри knowledge/ (напр. work/projects/.../README.md)." },
                    dir = new { type = "string", description = "Каталог внутри knowledge/ (если path не задан; имя берётся из slug)." },
                    slug = new { type = "string", description = "Опциональный slug имени файла (если не задан path)." },
                    knowledge_path = new { type = "string", description = "Корень репозитория knowledge (опционально: primary из --config)." },
                    knowledge_root_id = new { type = "string", description = "id корня из [knowledge.roots] (запись только в primary)." }
                },
                required = new[] { "type", "title" }
            })
        },
        new()
        {
            Name = "kb_get",
            Description = "Прочитать сущность графа KB по path, id или фильтру where (напр. { project: \"cascade-ide\" }). mode=outline (default): полный frontmatter (включая все fields) + секции + входящие/исходящие связи графа; mode=full: текст; mode=slice|path|mermaid: графовый запрос; section: конкретная секция.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    path = new { type = "string", description = "Относительный путь внутри knowledge/ (или идентификатор/алиас концепта)." },
                    id = new { type = "string", description = "Concept ID или идентификатор концепта." },
                    where = new { type = "object", description = "Фильтр для однозначного поиска узла в графе (напр. { project: \"cascade-ide\" } или { type: \"Project\", aliases: \"CIDE\" })." },
                    mode = new { type = "string", description = "outline (default) | full | slice | path | mermaid." },
                    section = new { type = "string", description = "Извлечь конкретную секцию по <!-- section:id --> или заголовку." },
                    target = new { type = "string", description = "Целевой путь/Concept ID для mode=path." },
                    hops = new { type = "integer", description = "Глубина окрестности для mode=slice|mermaid (1–4, default 1)." },
                    preview_lines = new { type = "integer", description = "Только mode=outline: строк превью на секцию (1–40, default 5)." },
                    offset = new { type = "integer", description = "Только mode=full: 1-based стартовая строка." },
                    limit = new { type = "integer", description = "Максимум строк (mode=full) или элементов (mode=slice, 1–500)." },
                    knowledge_path = new { type = "string", description = "Корень репозитория knowledge (опционально)." },
                    knowledge_root_id = new { type = "string", description = "id корня (напр. group, user)." }
                },
                required = Array.Empty<string>()
            })
        },
        new()
        {
            Name = "kb_update",
            Description = "Точечно обновить сущность KB по path/id/where: изменить поля frontmatter (set, add, remove), обновить/удалить секцию тела (section_id/section_content/delete_section), append_body или перенести (move_to) через OKF AST round-trip + git commit (ADR-027).",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    path = new { type = "string", description = "Относительный путь внутри knowledge/." },
                    id = new { type = "string", description = "Concept ID или идентификатор концепта." },
                    where = new { type = "object", description = "Поиск узла по полям графа (напр. { project: \"cascade-ide\" })." },
                    set = new { type = "object", description = "Установить/заменить поля frontmatter или extensions." },
                    add = new { type = "object", description = "Добавить значения в списки или ключи в словари frontmatter." },
                    remove = new { type = "object", description = "Удалить значения из списков или ключи из словарей (null удаляет весь ключ)." },
                    section_id = new { type = "string", description = "ID секции <!-- section:ID --> для обновления или удаления." },
                    section_content = new { type = "string", description = "Новое содержимое секции (если delete_section=false)." },
                    delete_section = new { type = "boolean", description = "true — удалить секцию section_id." },
                    append_body = new { type = "string", description = "Добавить блок текста в конец тела без перезаписи." },
                    body = new { type = "string", description = "Замена тела Markdown ниже frontmatter." },
                    move_to = new { type = "string", description = "Новый относительный путь внутри knowledge/ для переноса сущности." },
                    knowledge_path = new { type = "string", description = "Корень репозитория knowledge (опционально)." },
                    knowledge_root_id = new { type = "string", description = "id корня (запись только в primary)." }
                },
                required = Array.Empty<string>()
            })
        },
        new()
        {
            Name = "kb_delete",
            Description = "Удалить сущность KB по path/id/where. По умолчанию (force=false) запрещает удаление, если на узел ссылаются другие узлы графа. История сохраняется в git (ADR-027).",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    path = new { type = "string", description = "Относительный путь внутри knowledge/." },
                    id = new { type = "string", description = "Concept ID или идентификатор концепта." },
                    where = new { type = "object", description = "Поиск узла по полям графа." },
                    force = new { type = "boolean", description = "true — удалить даже при наличии входящих ссылок в графе (default false)." },
                    knowledge_path = new { type = "string", description = "Корень репозитория knowledge (опционально)." },
                    knowledge_root_id = new { type = "string", description = "id корня (запись только в primary)." }
                },
                required = Array.Empty<string>()
            })
        },
        new()
        {
            Name = "kb_list",
            Description = "Проекция графа OKF по узлам и связям в knowledge/. Поддерживает булев фильтр where (and/or/not, операторы eq/neq/in/not_in/contains/exists по любым YAML-полям, tag и связям connected_to/edge_kind, а также плоский { state: \"active\", parent: \"...\" }), стандартные фильтры (type, domain, world, contour, layer, scope, project, status, trust, epistemic, edge_kind, connected_to, subdir, query) и validate=true.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    knowledge_path = new { type = "string", description = "Корень репозитория knowledge (опционально: primary из --config)." },
                    knowledge_root_id = new { type = "string", description = "id корня из [knowledge.roots] или [[knowledge.read_only]]." },
                    subdir = new { type = "string", description = "Подкаталог внутри knowledge/ (пусто = весь knowledge/, '.' = только корневые hub-файлы)." },
                    type = new { type = "string", description = "Тип концепта OKF." },
                    where = new { type = "object", description = "Булев фильтр по полям frontmatter/extensions и связям: { field: value | { eq, neq, in, not_in, contains, exists }, and: [...], or: [...], not: {...}, tag, connected_to, edge_kind }." },
                    include_fields = new { type = "boolean", description = "true — включить все fields (extensions) в элементы выдачи (default false)." },
                    domain = new { type = "string", description = "Домен (domain:, idea.domain или dod.domain)." },
                    world = new { type = "string", description = "Мир или world.subworld." },
                    contour = new { type = "string", description = "Контур: u | u-human | u-ai | g | o." },
                    layer = new { type = "string", description = "Слой памяти: hot-stub | l1 | on-demand." },
                    scope = new { type = "string", description = "Скоуп." },
                    project = new { type = "string", description = "Проект из frontmatter project:." },
                    status = new { type = "string", description = "Статус OKF: stable | draft | deprecated." },
                    trust = new { type = "string", description = "Уровень доверия: unverified | machine-confirmed | human-reviewed." },
                    epistemic = new { type = "string", description = "Эпистемическая основа: fact | inference | hypothesis | synthesis." },
                    edge_kind = new { type = "string", description = "Концепты с ребром вида: Parent | Implementation | Supersedes | DependsOn | MarkdownLink | RelatedWorld | SourceResource." },
                    connected_to = new { type = "string", description = "Concept ID или внешний URI, с которым связан узел." },
                    query = new { type = "string", description = "Подстрока по id, title и description концепта." },
                    validate = new { type = "boolean", description = "true — добавить отчёт валидации OKF (ошибки + граф + контуры)." },
                    include_warnings = new { type = "boolean", description = "true — включить старые предупреждения W* при validate=true (default false)." },
                    limit = new { type = "integer", description = "Максимум записей при выборке (1–500, default 200)." },
                    allowed_roots = new { type = "array", items = new { type = "string" }, description = "Ограничение поиска (CDP facet injects)." }
                },
                required = Array.Empty<string>()
            })
        },
        new()
        {
            Name = "recall_knowledge",
            Description = "Unified KB recall — auto picks corpus (tags/search) then hot notes. Prefer this over search_agent_notes.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    query = new { type = "string", description = "Free text or tag-like topic to find in KB." },
                    layer = new { type = "string", description = "auto | corpus | hot (default auto)." },
                    limit = new { type = "integer", description = "Max hits 1–50 (default 15)." },
                    active_scope = new { type = "string", description = "Scope-first rank boost (CDP-ADR-0210)." },
                    primary_project_id = new { type = "string", description = "[PRIMARY:project-id] rank boost." },
                    scope_only = new { type = "boolean", description = "Corpus filter to scope/primary paths only." },
                    workspace_path = new { type = "string", description = "Hot layer only; optional when primary root from --config." }
                },
                required = new[] { "query" }
            })
        },
        new()
        {
            Name = "get_definition",
            Description = "LLM-native pack: прочитать definition/misconception card (definitions/<id>.md). Возвращает fields + llm_cue + markdown. pack_id (напр. agent-operations-cdp) или pack_path; без pack — поиск по packs под allowed roots.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    definition_id = new { type = "string", description = "Id карточки, напр. debug-radius." },
                    pack_id = new { type = "string", description = "Id из pack.toml (напр. agent-operations-cdp)." },
                    pack_path = new { type = "string", description = "Относительный путь к каталогу pack/ внутри knowledge/." },
                    knowledge_path = new { type = "string", description = "Корень репозитория knowledge. Опционально: primary из --config." },
                    knowledge_root_id = new { type = "string", description = "Опционально. id корня из --config." },
                    allowed_roots = new { type = "array", items = new { type = "string" }, description = "Ограничение поиска (CDP facet injects)." }
                },
                required = new[] { "definition_id" }
            })
        },
        new()
        {
            Name = "list_pack",
            Description = "LLM-native pack: meta + definition_ids + process_ids + procedure_ids. Без pack_id — список packs в scope. CDP dogfood: pack_id=epistemic-scene.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    pack_id = new { type = "string", description = "Id из pack.toml." },
                    pack_path = new { type = "string", description = "Относительный путь к pack/ внутри knowledge/." },
                    knowledge_path = new { type = "string", description = "Корень репозитория knowledge." },
                    knowledge_root_id = new { type = "string", description = "Опционально. id корня из --config." },
                    allowed_roots = new { type = "array", items = new { type = "string" }, description = "Ограничение поиска (CDP facet injects)." }
                },
                required = Array.Empty<string>()
            })
        },
        new()
        {
            Name = "get_process",
            Description = "LLM-native pack: Guided Graph process из processes.toml (steps/gate/definition_anchors). Default pack=epistemic-scene, process=bug-radius-shrink. Agent Env: policy suggested_next=ask (без CIDE enqueue).",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    process_id = new { type = "string", description = "Id процесса (default bug-radius-shrink)." },
                    pack_id = new { type = "string", description = "Id pack (default epistemic-scene)." },
                    pack_path = new { type = "string", description = "Относительный путь к pack/." },
                    knowledge_path = new { type = "string", description = "Корень репозитория knowledge." },
                    knowledge_root_id = new { type = "string", description = "Опционально. id корня из --config." },
                    allowed_roots = new { type = "array", items = new { type = "string" }, description = "Ограничение поиска (CDP facet injects)." }
                },
                required = Array.Empty<string>()
            })
        },
        new()
        {
            Name = "get_procedure",
            Description = "LLM-native pack: when-card procedure из procedures.toml (host-rule analogue; ADR-0003). Default pack=epistemic-scene, procedure=kolb-journal-park. Тоньше process: trigger + 3–7 steps.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    procedure_id = new { type = "string", description = "Id procedure (default kolb-journal-park)." },
                    pack_id = new { type = "string", description = "Id pack (default epistemic-scene)." },
                    pack_path = new { type = "string", description = "Относительный путь к pack/." },
                    knowledge_path = new { type = "string", description = "Корень репозитория knowledge." },
                    knowledge_root_id = new { type = "string", description = "Опционально. id корня из --config." },
                    allowed_roots = new { type = "array", items = new { type = "string" }, description = "Ограничение поиска (CDP facet injects)." }
                },
                required = Array.Empty<string>()
            })
        },
        new()
        {
            Name = "radius_gate_check",
            Description = "Agent-side effectiveness gate: шаг OK iff delta_radius < 0; Bug DoD iff open_hypothesis_count==0. policy continue|ask. Перед promote claim.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    delta_radius = new { type = "number", description = "Изменение debug-radius на шаге (отрицательное = shrink)." },
                    open_hypothesis_count = new { type = "integer", description = "Опционально: размер remaining H после шага." },
                    claim = new { type = "string", description = "Опционально: текст claim/гипотезы для аудита." }
                },
                required = new[] { "delta_radius" }
            })
        }
        ];

        // All handlers in this facade return a markdown text report — declare it
        // once here so code-mode clients render a typed signature (string) for
        // every tool instead of an opaque unknown.
        foreach (var tool in tools)
            tool.OutputSchema ??= Schema(new
            {
                type = "string",
                description = "Markdown text report from the AgentNotes tool."
            });

        return tools;
    }

    public static IReadOnlyList<(string Name, string Description)> ListSummaries() =>
        Build()
            .Select(t => (t.Name, t.Description ?? ""))
            .ToArray();
}
