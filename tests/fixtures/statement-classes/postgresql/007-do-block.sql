-- Anonymous code is administration; its text is not checked.
DO $$ BEGIN RAISE NOTICE 'hi'; END $$;
DO LANGUAGE plpgsql $body$ BEGIN PERFORM 1; END $body$;
