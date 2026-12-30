# One buffer per print job

Status: merged as PR #41 (`main` `e06197c`, 2026-12-29), which supersedes the implementation of the draft PR #16. Not released.
Windows: the owner performed the combined RC.18 check, which contains the seven printing checks, and accepted it overall on 2026-12-30 ("It works"); single results were not reported
([Windows plan](windows-validation-rc18.md)).
Authorized by the owner on 2026-12-29 for RC.18 (PRINT BUFFER WINS). The change itself is draft pull request 16 of 2026-12-24, applied to the current source without conflicts.

## Change

Printing draws a Letter page at 600 DPI in 9 bands. Every band used to get its own PDFium bitmap, a 16 MB copy and a 12.6 MB converted copy. Now a job has one buffer of about 16 MB:
PDFium draws into it and the pixels are converted in place. Resolution, scaling, placement, page order, the print window, cancelling and the messages are unchanged.

- The buffer belongs to one job and is released with it, also when the job is cancelled or fails. Jobs never share one.
- It grows if a later page needs more. Every band is cleared to white before it is drawn, so nothing of an earlier page can show.
- Cancelling is looked at between pages, as before.

## Measured

Mac, `print-bands 10`, twice each, `main` `7154258` against this branch. No printer and no Windows drawing.

| | Before | After |
|---|---|---|
| Managed memory allocated per page | 225 MB | 0 MB (one buffer per job) |
| Full garbage collections in 10 pages | 52 to 54 | 0 |
| Working set afterwards | 178 to 185 MB | 111 to 135 MB |
| Median time per page, short / long document | 67 to 69 / 106 ms | 49 / 90 to 91 ms |

## Checks

- Byte for byte the same pixels as with a bitmap per band: every template, one and several pages, at 600 DPI (`PrintedPassdownBandTests`), and synthetic pages at three sizes with odd widths and short
  last bands (`PrintBandBufferTests`).
- Repeated printing in any page order, also after a page that couldn't be drawn; a buffer that is too small is refused before anything is written.
- The corrected preview tests ([RC.18 final corrections](rc18-final-corrections.md), D) pass together with this and each alone.
- **Not covered on the Mac:** the Windows print window, drivers, spooling, and cancelling or failing in the middle of a job. That code was not changed apart from handing on the buffer; it was
  read, not run. [Windows plan](windows-validation-rc18.md), part P.

**Product specification:** Reviewed — no changes required.
**Architecture documentation:** Updated — `pdf-and-printing.md`.
