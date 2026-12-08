---
name: restaurant-domain
description: Analyze and implement restaurant business workflows in KD_Restaurant, including branches, menus, tables, reservations, orders, customers, memberships, payments, employees and revenue. Use for restaurant-domain features.
---

# Restaurant Management Domain

Understand the existing business logic before implementing features.

Important business areas:

1. Branch management.
2. Menu and food management.
3. Table and reservation management.
4. Orders and order details.
5. Customer profiles.
6. Membership and loyalty points.
7. Payments and invoices.
8. Employee and role management.
9. Revenue and business reports.

Rules:

- Inspect existing entities and workflows before adding new ones.
- Maintain consistency between orders, order details and payments.
- Validate order status transitions.
- Prevent unauthorized access to branch-specific information.
- Define which operations are global and which are branch-specific.
- Avoid duplicate business logic across controllers.
- Preserve existing customer and admin workflows.

For each feature, describe the business flow and affected database entities before implementation.