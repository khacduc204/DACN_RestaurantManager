---
name: ui-ux-design-system
description: Standardize and improve the UI/UX, HTML, CSS, Razor Views, responsive layouts and visual design system of KD_Restaurant. Use when redesigning pages, fixing inconsistent styling, creating shared components or improving frontend quality.
---

# UI/UX Design System — KD_Restaurant

## 1. Main Objective

Create a consistent, elegant, modern and professional restaurant website.

The website must have a unified design language across:
- Customer-facing website.
- Admin dashboard.
- Branch management pages.
- Menu and food pages.
- Reservation and ordering pages.
- Customer and employee management pages.

Do not redesign randomly on individual pages.

## 2. Design Direction

Preferred visual style:
- Elegant and premium restaurant aesthetic.
- Modern Asian-European visual identity.
- Dark charcoal and warm neutral backgrounds where appropriate.
- Warm gold or bronze accent colors.
- Clear typography and visual hierarchy.
- Spacious layouts with consistent spacing.
- Professional restaurant photography.
- Subtle borders, shadows and hover effects.

Avoid:
- Excessive gradients.
- Excessive animations.
- Random colors.
- Inconsistent border radiuses.
- Oversized typography.
- Overcrowded layouts.
- Generic template appearance.

## 3. HTML and Razor Standards

- Follow ASP.NET Core MVC Razor conventions.
- Reuse shared layouts and partial views.
- Use semantic HTML5 elements.
- Keep HTML structure clean and readable.
- Avoid unnecessary nested div elements.
- Use consistent class naming.
- Avoid duplicated markup.
- Do not put business logic inside Views.
- Preserve existing Razor model bindings and form behavior.

## 4. CSS Standards

- Centralize global design tokens.
- Use CSS variables for colors, typography, spacing, shadows and border radiuses.
- Avoid repeated CSS declarations.
- Avoid unnecessary !important.
- Avoid inline styles unless necessary.
- Avoid conflicting selectors.
- Organize CSS by component or page.
- Ensure responsive behavior on desktop, tablet and mobile.
- Reuse existing local assets and libraries when possible.

## 5. Component Standards

Create reusable UI components for:
- Header and navigation.
- Footer.
- Buttons.
- Form controls.
- Cards.
- Tables.
- Modal dialogs.
- Badges and status labels.
- Pagination.
- Alerts and notifications.
- Dashboard statistics.

Components must maintain consistent styling and behavior.

## 6. Responsive Design

Every redesigned page should support:
- Desktop.
- Tablet.
- Mobile.

Check:
- Navigation behavior.
- Grid and column layouts.
- Tables and horizontal overflow.
- Form usability.
- Image proportions.
- Spacing and typography.

## 7. Existing Project Protection

Before changing frontend code:

1. Inspect existing layouts.
2. Inspect CSS files and asset dependencies.
3. Identify Bootstrap or other CSS framework usage.
4. Inspect JavaScript dependencies.
5. Identify duplicated or conflicting CSS.
6. Identify reusable components.

Never:
- Delete existing libraries without checking dependencies.
- Break existing Razor functionality.
- Remove form validation.
- Change backend business logic during visual redesign.
- Replace the entire frontend without approval.

## 8. Implementation Workflow

For each redesign task:

1. Analyze the current page.
2. Identify UI/UX problems.
3. Propose the new layout.
4. Define reusable components and CSS changes.
5. Identify affected files.
6. Wait for approval before major changes.
7. Implement incrementally.
8. Check desktop, tablet and mobile layouts.
9. Verify all forms, links, buttons and interactions.
10. Check for CSS conflicts and regressions.

## 9. Quality Requirements

The final interface should:
- Have consistent colors and typography.
- Use consistent spacing and components.
- Have clear navigation.
- Be visually balanced.
- Be responsive.
- Preserve all existing functionality.
- Avoid duplicated or conflicting CSS.

Do not claim that a page is fully tested unless it has actually been verified.