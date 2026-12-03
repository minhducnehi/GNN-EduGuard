"""Availability rules shared by graph construction and temporal snapshots."""
import numpy as np
import pandas as pd

UNKNOWN_WEEK = 1_000_000


def event_week(days):
    """Week1 is days0..6; never move events after week16 backwards into week16."""
    values = pd.to_numeric(days, errors="coerce")
    return (np.floor(values / 7) + 1).clip(lower=1).fillna(UNKNOWN_WEEK).astype(int)


def assessment_weeks(rows):
    """A submitted assessment is visible on submission, its score only on release.

    OULAD supplies date_submitted, not the date a mark became visible. Missing
    score_available_day must therefore keep score-based evidence out of early
    predictions; substituting the deadline or submission date invents availability.
    """
    submission = event_week(rows["date_submitted"])
    if "score_available_day" not in rows:
        return submission, pd.Series(UNKNOWN_WEEK, index=rows.index, dtype=int)
    released = pd.to_numeric(rows["score_available_day"], errors="coerce")
    valid = released.notna() & (released >= pd.to_numeric(rows["date_submitted"], errors="coerce"))
    return submission, event_week(released.where(valid))


def cannot_reach_attendance_threshold(attended, held, course_sessions=9, threshold=0.8):
    """Mathematical shortfall under the configured course; not an official sanction."""
    maximum = float(attended) + max(0.0, float(course_sessions) - float(held))
    return maximum / float(course_sessions) < threshold - 1e-9
