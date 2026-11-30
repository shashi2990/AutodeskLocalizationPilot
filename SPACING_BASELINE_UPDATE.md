# Existing spacing baseline update

- MinimumGapPx is 3.5 px, matching the consistently measured Autodesk list spacing.
- SpacingPrecisionPx (0.15 px) compensates for browser fractional-pixel rounding, not actual gaps.
- AllowTouchingListItems permits 0 px *outer-box* gaps only for sibling LI elements in the same list, as used by navigation/header/footer. It does not disable overlap checks, clipping checks, or spacing checks for other elements.
- Strict CI assertions are unchanged: any reported issue still fails the test.
- The 11 cross-language horizontal-position failures are not suppressed. Several appear caused by translation length or inline wrapping, but determining the intended alignment baseline requires additional design validation.
- The German `Kurzbefehl` / `Tasten für temporäre Überschreibung` overlapping link boxes are retained as a possible genuine defect; verify highlighted screenshot and rendered text rectangles.

## Files changed
- `Utilities/UiLayoutAudit.cs`: configurable fractional spacing and intentional touching LI-box exception.
- `ui-layout-config.json`: baseline parameters.

## Validation
- Static source edits and ZIP integrity checked. No .NET SDK or browser execution was available here.
