.PHONY: check images
check:
	python3 -m unittest discover -s tests -v
	python3 Docs/validate_docs.py --root . --strict
	git diff --check
	git diff --cached --check

images:
	bash linux/build-images
