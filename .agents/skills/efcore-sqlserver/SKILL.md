---
name: efcore-sqlserver
description: Inspect, design and modify Entity Framework Core entities, DbContext, SQL Server relationships, LINQ queries and database migrations in KD_Restaurant. Use when working with database operations.
---

# EF Core and SQL Server

1. Inspect the existing DbContext before modifying database logic.
2. Read existing entity classes and configurations.
3. Understand primary keys, foreign keys and navigation properties.
4. Check existing migrations before creating new migrations.
5. Avoid duplicate relationships and unnecessary columns.
6. Use asynchronous database operations where appropriate.
7. Avoid N+1 query problems.
8. Use transactions for operations that must succeed or fail together.
9. Never drop or recreate the database without explicit approval.
10. Check migration compatibility with existing data.

For database changes, report:
- Tables affected.
- Columns and relationships changed.
- Migration required.
- Data compatibility risks.
- Validation steps.