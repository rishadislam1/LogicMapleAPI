# Enrolled learning

The active commerce grant is the enrolment entitlement. The library also accepts existing time-limited Media access. An unstarted learner receives the earliest active purchased edition, or the latest released edition for legacy access. Learning persists a separate study record on the first lesson open, note, schedule, completion or upgrade. Refreshing a catalogue or buying a bundle cannot silently replace that record.

A learner can explicitly switch to the latest released edition. This resets completions and the resume pointer. Notes follow stable lesson IDs. Removed lessons have no displayed notes. Completing every lesson in order by learner confirmation finishes the edition. Progress does not imply verified viewing time. The current edition and monotonic revision must both match on write. A conflict requires a fresh read.

Course grants authorize assets at product scope. Prerequisites govern lesson navigation and lesson payloads. Refunds disable further study reads and writes once the last active grant expires. Study history is retained. Instructor reports count recorded starts by current study edition, including retained history, and omit member identities, schedules and notes.

The study schedule stores one upcoming UTC session and its original zone. The API worker checks up to 25 due sessions each minute and rechecks access. Delivery is in-app only. A stable source ID deduplicates retries. Completing the course clears pending reminders. Apply Learning Enrolments and Notifications StudyReminders before starting this host. No additional services or credentials are needed.
