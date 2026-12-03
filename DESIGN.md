# Visual and interaction direction

## Character

A calm, professional finance workspace with strong typography and a polished review experience. Build an actual application shell with data-dense screens. Avoid oversized marketing heroes, decorative gradients, glass panels, and meaningless charts.

## Tokens

| Token | Value | Use |
|---|---|---|
| Canvas | #F6F8FC | Page background |
| Surface | #FFFFFF | Cards, forms, tables |
| Text | #172033 | Primary copy |
| Secondary | #596579 | Supporting text |
| Border | #DDE3ED | Dividers and controls |
| Primary | #4057D6 | Primary actions and active navigation |
| Success | #16734B | Approved/delivered |
| Warning | #8A5200 | Review required |
| Error | #B42318 | Errors and failures |

Use system sans-serif fonts initially, 14–16 px body text, 28–32 px page titles, and tabular numerals for money. Use an 8 px spacing rhythm, subtle shadows, and 10–14 px panel radii. Status badges always include text; verify contrast on the actual background.

## Layout

- Desktop sidebar: approximately 224 px, with InvoiceDesk wordmark, Overview, Invoices, Activity, and later Settings. Include a persistent Demo mode label.
- Main header: page title, short contextual description, and one primary action.
- Inbox: compact summary strip, filter toolbar, and a full-width table with readable row spacing.
- Review: document viewport with page/open controls beside a form grouped into Supplier, Invoice details, Line items, and Totals. Put validation issues near the affected fields.
- Review footer: visible save state and Save draft / Approve actions. Ensure it never hides the last form fields.
- Below 900 px, use document/form tabs or a stacked layout. Sidebar becomes a drawer. Tables may scroll within their own container; the page must not overflow horizontally.

## First-minute experience

Seed useful sample data. Show a short dismissible hint: “Open an invoice to review extracted fields.” Provide Download sample invoice beside Upload. Label fixture extraction as “Demo extraction · sample document” and unknown documents as “Manual entry · demo provider cannot extract this document.”

## Required states

Upload progress, queued, processing, failed, needs review, approved, no search results, no invoices, stale edit conflict, provider unavailable, export retry pending, and successful export. Avoid blocking the entire screen for background work. Preserve user input after recoverable errors.

## Accessibility and screenshot targets

Use semantic labels, clear focus rings, keyboard-accessible menus, descriptive icon button names, and aria-live announcements for status changes. Respect reduced motion. Test at 1440×900 and 390×844.

Capture three actual screens after implementation: populated inbox, review with a highlighted totals issue, and approved invoice with export history. Use synthetic names, legible amounts, and no personal contact information.
