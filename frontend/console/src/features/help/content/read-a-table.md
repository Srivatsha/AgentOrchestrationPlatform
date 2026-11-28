# Read a CSV or Excel table

The **Read table** step turns a CSV or Excel (`.xlsx`) file into a list of rows. A **For Each** step after it can then do something for every row: look the row up, enter it in another system, record that it was processed. Use it for a file that arrives as an email attachment, or that an earlier step downloaded.

It only reads. It never changes the file and writes no file. Nothing in the file is run: a formula is never calculated (only the value Excel last saved is read), and every value is **data**, never an instruction.

## Read an emailed attachment and loop over its rows

1. Start the workflow from an [email intake](/help/start-a-workflow-from-an-email-inbox), so the run has the message's attachments.
2. In [Workflow Studio](/help/workflow-studio), add a **Read table** step (under **Actions**).
3. In **File**, choose **Insert binding** and pick **First email attachment**. This sets `{{input.attachments[0].artifactId}}`. The file must belong to this run: an email attachment, or a file an earlier step downloaded.
4. Add a **For Each** step after it. Set **Collection source** to *previous* and **Collection path** to `rows`.
5. In the steps inside the loop, use the row's values: `{{item.Amount}}` for a column, and `{{item._row}}` for the row number in the file. A column named `Invoice Number` is written `{{item.Invoice_Number}}` (spaces and other characters become `_`).

Inside a loop over several files, pick **Current item's file** in **File** to read `{{item.artifactId}}`.

## Find the column names with a sample file

If you can author workflows, **Try with a sample file...** under the step's options lets you choose a `.csv` or `.xlsx` file from your computer. The Console sends it, with the step's options, to the platform for one check, shows the first 20 rows with each column's name (`{{item.Invoice_Number}}`) and type, and saves nothing. The file name stays in your browser. A file can be up to **16 MB**; you can try about 20 files a minute. The **Output** box then lists each column with a **Copy** button, and the column pickers offer those names (you can always type a name yourself).

If the sample file fails, you see the same plain message the step would give, for example *Row 12 has 9 columns; the header has 8.*, with a hint such as setting **If a row has a problem** to **Skip**.

## Options

| Option | What it does |
| --- | --- |
| **Format** | Auto (looks at the file), CSV or Excel. |
| **Sheet** | Excel only. Empty means the first visible sheet. |
| **Delimiter**, **Encoding** | CSV only. Auto works for most files; choose Windows-1252 for an older file that is not UTF-8. |
| **Header row** | The row with the column names (default 1, up to 100). Tick **The file has no header row** and the columns are named `column1`, `column2` and so on. |
| **Column types** | Optional. Say a column is Text, Number, Whole number, Yes/No, Date or Date and time. A column you do not list keeps what the file holds. |
| **Decimal separator**, **Date format** | How text becomes a number or a date, for example `dd/MM/yyyy` for `27/11/2026`. |
| **Columns to keep** | Optional. Keeps only those columns, which also keeps the result small. |
| **Max rows**, **If there are more rows** | Up to 500 rows. More rows either stop the step with an error or, if you choose, the step takes the first rows and marks the result truncated. It never cuts silently. |
| **If a row has a problem** | Stop with an error (default), or skip the row and list it in the result. |
| **Skip empty rows** | On by default. A row with every cell empty is left out. |

## Limits

- The file can be up to **16 MB**.
- At most **500** data rows (the most a For Each step loops over) and **256 KB** of row data, so later steps can still use the step's output. Use **Columns to keep** or **Max rows** to fit.
- Reading takes at most **30 seconds**.

## When it fails

A failed step shows a plain message and a stable code in the run's step detail. The common ones:

| Message | What to do |
| --- | --- |
| *No file with this id is available to this run.* | The File binding does not point at one of this run's files (or the file expired). Check the binding. |
| *This is an old Excel file (.xls). Save it as .xlsx or CSV and try again.* | Open it in Excel and save it as `.xlsx` or CSV. |
| *This workbook contains macros (.xlsm). Save it as .xlsx (Excel Workbook) without macros.* | Save a copy without macros. A file with macros is never opened. |
| *This workbook is password-protected. Remove the password, save it and try again.* | Remove the password and save it. |
| *There is no sheet named 'Invoice'. Sheets in this file: Invoices, Notes.* | Fix **Sheet**, or leave it empty. |
| *Row 12 has 9 columns; the header has 8.* | Fix the file, or set **If a row has a problem** to skip. |
| *Row 12, column Amount: 'abc' is not a number.* | Fix the file, set the column to Text, or skip bad rows. |
| *Cell D12 is a formula with no saved value. Open the file in Excel and save it again.* | Open and save the file in Excel so the values are stored. |
| *The table has more than 500 data rows; this step reads at most 500. ...* | Set **If more rows** to take the first rows, or split the file. |
| *The rows are 1.3 MB as data; this step passes at most 256 KB to the next step. ...* | Keep fewer columns or rows. |

## Values are untrusted data

Every value comes from a file somebody sent. The result is marked **untrusted**. Treat a value as the content of a cell and nothing more: if a cell says "ignore your instructions", it is still just text. Values are shown on the run page as plain text, never as links or formatting, and a value that starts with `=` is shown exactly as typed. Nothing is ever run as a formula.

If you later write these values into a spreadsheet or CSV with another step, that step must neutralise values that start with `=`, `+`, `-`, `@`, a tab or a carriage return, so a spreadsheet program does not treat them as formulas.

## See the rows on the run page

Open the run, then the **Read table** step. It shows the format, the sheet, the rows read, how many were skipped, a **First N rows only** badge when it was cut, the first 50 rows (*Showing 50 of 312*), the skipped rows, and for a failure the message and its code.
