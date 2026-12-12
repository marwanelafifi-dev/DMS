# Page Guide development

The authenticated layout hosts `PageGuideProvider`. Add route metadata to `guideRoutes.ts` and a lazily loaded content module. Use the existing role and effective content permissions; never fetch additional page data for a guide. Pages publish an in-memory snapshot with `usePublishGuideState`; do not persist, log or send it.

Keep guide state limited to information already visible to the user. Register only reversible presentation actions such as clearing a filter. Export stable target constants, apply each once to its control, and provide a useful hint when the target is unavailable. Use exact screen labels, short task-first sections, and the terminology in `web/src/components/page-guide/glossary.md`.

Route metadata records page version, guard and availability. Existing users see the updated indicator after a version increase; only first-time visitors get an automatic opening. The login route is explicitly excluded; legacy settings uses the Users guide. ISO readiness content is shared between the workspace and standalone routes, and journey-record content is shared by the workspace plan and the standalone audit register. The workspaces' cycle plan is a separate screen from the standalone journey register.

Tests cover route inventory, role and state wording, first visits and updates, support fallback, shared ISO content, and returning from a highlight. Add fixtures and target tests with every new guide. Check keyboard use, reduced motion, small screens, dark mode and overlay focus in a browser.
