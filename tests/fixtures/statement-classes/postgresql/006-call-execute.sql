-- Procedures, and prepared statements classed by what they prepared.
CALL refresh_totals();
PREPARE wipe AS DELETE FROM orders;
EXECUTE wipe;
EXECUTE unknown_plan;
