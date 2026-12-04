import unittest
from import_gameplay import gameplay_text


class GameplayTests(unittest.TestCase):
    def test_only_gameplay_and_its_subsections_are_extracted(self):
        raw = '<p>Lead text.</p><h2><span>Gameplay</span></h2><p>Racing requires steering.<sup class="reference">[1]</sup></p><h3>Controls</h3><p>Braking is manual.</p><h2>Reception</h2><p>Critics liked music.</p>'
        self.assertEqual('Racing requires steering.\n\nBraking is manual.', gameplay_text(raw))

    def test_missing_gameplay_does_not_fall_back_to_unrelated_prose(self):
        self.assertEqual('', gameplay_text('<h2>Plot</h2><p>A tale of racing.</p>'))
