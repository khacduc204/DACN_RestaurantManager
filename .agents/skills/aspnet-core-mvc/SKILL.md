---
name: aspnet-core-mvc
description: Work on the existing KD_Restaurant ASP.NET Core MVC application, including Controllers, Models, Views, routing, dependency injection, middleware and application architecture. Use when implementing or debugging MVC features.
---

# ASP.NET Core MVC Development

When working on KD_Restaurant:

1. Inspect the existing MVC architecture before changing code.
2. Follow the current Controller, Model, View and Service organization.
3. Reuse existing components instead of creating duplicate implementations.
4. Check dependency injection registrations before introducing services.
5. Follow existing routing conventions.
6. Keep business logic out of Views.
7. Validate ModelState and user input.
8. Check authentication and authorization for protected actions.
9. Preserve existing UI behavior.
10. Run `dotnet build` after implementation.

Before modifying files, report:
- Current implementation.
- Proposed changes.
- Files affected.
- Potential regression risks.