---
name: code-review-testing
description: Review, debug and test KD_Restaurant code changes. Use after implementing features, investigating errors, validating database changes or preparing the application for graduation defense.
---

# Code Review and Testing

1. Inspect the affected code and its dependencies.
2. Identify compile-time errors and potential runtime errors.
3. Check null handling and validation.
4. Review authentication and authorization.
5. Check database consistency and transaction handling.
6. Identify performance and security issues.
7. Check for regressions in existing functionality.
8. Run `dotnet build`.
9. Run relevant automated tests if available.
10. Report checks that could not be performed.

Never claim that a feature works unless it has been verified.

Final report must include:
- Issues found.
- Severity.
- Files affected.
- Tests executed.
- Build result.
- Remaining risks.