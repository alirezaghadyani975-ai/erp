/* =====================================================================
   50 - تقویم کاری سالانه (docs/work-calendar-design.md)

   - WorkCalendars: سالی که شرکت برایش تقویم تعریف کرده، با روزهای تعطیل هفته. سالی که اینجا نیست تقویم ندارد و همه روزهایش
     معمولی حساب می‌شود (مهلت‌ها و مدت‌ها مثل قبل، بدون کنار گذاشتن تعطیلات).
   - CalendarDays: روزهای خاص همان سال. IsHoliday = 1 تعطیل (مناسبت، تعطیلی شرکت)؛ 0 = روز تعطیل هفته‌ای که استثنائاً کاری است.
   - IsTentative: تاریخ قمریِ محاسبه‌شده که ممکن است با تقویم رسمی یک روز فرق کند.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

CREATE TABLE base.WorkCalendars (
    Id          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_WorkCalendars PRIMARY KEY,
    PersianYear SMALLINT NOT NULL CONSTRAINT UQ_WorkCalendars_Year UNIQUE,
    Weekend     TINYINT  NOT NULL,                          -- جمع 2 به توان شماره روز (0 یکشنبه ... 4 پنجشنبه، 5 جمعه، 6 شنبه)؛ فقط جمعه = 32
    CONSTRAINT CK_WorkCalendars_Year CHECK (PersianYear BETWEEN 1390 AND 1500),
    CONSTRAINT CK_WorkCalendars_Weekend CHECK (Weekend < 127)   -- حداقل یک روز هفته کاری است
);
GO

CREATE TABLE base.CalendarDays (
    Id          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CalendarDays PRIMARY KEY,
    CalendarId  INT           NOT NULL CONSTRAINT FK_CalendarDays_Calendar REFERENCES base.WorkCalendars (Id) ON DELETE CASCADE,
    [Date]      DATE          NOT NULL CONSTRAINT UQ_CalendarDays_Date UNIQUE,
    IsHoliday   BIT           NOT NULL,
    Title       NVARCHAR(150) NOT NULL,
    IsTentative BIT           NOT NULL CONSTRAINT DF_CalendarDays_Tentative DEFAULT (0)
);
CREATE INDEX IX_CalendarDays_Calendar ON base.CalendarDays (CalendarId, [Date]);
GO

PRINT N'تقویم کاری آماده شد.';
GO
