-- Dollar-quoted text is a string, never SQL.
SELECT $$DROP TABLE orders; DELETE FROM orders$$ AS text;
SELECT $tag$ GRANT ALL ON orders TO public $tag$;
CREATE FUNCTION g() RETURNS void LANGUAGE plpgsql AS $$ BEGIN DELETE FROM orders; END $$;
