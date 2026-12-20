# AGENTS.md — KD_Restaurant

## 1. Project Overview

Project: KD_Restaurant
Type: Graduation Project
Domain: Restaurant Chain Management System
Architecture: ASP.NET Core MVC
Framework: .NET 8
Database: SQL Server
ORM: Entity Framework Core

Project status: Existing project. Extend the current implementation instead of rebuilding it.

## 2. Main Objectives

- Develop a restaurant chain management system supporting 3 branches.
- Maintain existing customer-facing and administrative functionality.
- Improve branch management, orders, reservations, customers and revenue management.
- Add practical AI-based revenue forecasting and business analytics.
- Prepare the system for graduation project demonstration.

## 3. Mandatory Rules

- Always inspect existing code before making changes.
- Never rewrite the entire project without explicit approval.
- Never delete existing features without approval.
- Never assume database tables, properties or relationships exist.
- Reuse existing Models, Services, Controllers and Views when appropriate.
- Avoid unnecessary dependencies and architectural changes.
- Follow the existing naming conventions and coding style.
- Do not expose connection strings, passwords or secrets.
- Validate user input and enforce authorization on protected operations.

## 4. Database Rules

- Inspect KDContext and existing entity configurations before changing the database.
- Preserve existing data and relationships.
- Explain every proposed schema change before implementation.
- Do not drop tables or delete production-like data.
- Use EF Core migrations when appropriate.
- Check migration compatibility before applying changes.

## 5. Branch Management Rules

- Inspect the current database and business logic before designing branch management.
- Identify which entities need branch-level ownership.
- Ensure branch-specific data is isolated where required.
- Ensure administrators can access permitted cross-branch reports.
- Do not assume the existing project already supports multi-branch operations.

## 6. AI Rules

- Inspect available historical data before proposing AI features.
- Prefer realistic and demonstrable AI functionality.
- Explain required input data, output, model and evaluation method.
- Do not fabricate predictions or training results.
- Clearly distinguish actual AI predictions from ordinary statistical calculations.

## 7. Development Workflow

For every feature:

1. Inspect related files.
2. Explain the current implementation.
3. Identify the problem or missing functionality.
4. Propose the implementation plan.
5. List files and database objects that will change.
6. Wait for approval before significant modifications.
7. Implement incrementally.
8. Run dotnet build.
9. Run relevant tests and verify affected workflows.
10. Report modified files, results and remaining issues.

## 8. Current Priority

The graduation defense deadline is 14 days away.

Prioritize:
- System stability.
- Core restaurant management workflows.
- Three-branch management.
- Revenue reporting and dashboard.
- Practical AI functionality.
- Testing and presentation readiness.

Avoid spending time on unnecessary refactoring or cosmetic changes before critical functionality is complete.