import unittest
from import_zim import extract


class ExtractionTests(unittest.TestCase):
    def test_short_game_intro_is_preserved(self):
        game = extract('<table class="infobox ib-video-game"></table><p>The Gladiators of Rome is a 2002 action strategy game.</p>',
                       'The Gladiators of Rome', 'The_Gladiators_of_Rome')
        self.assertEqual('The Gladiators of Rome is a 2002 action strategy game.', game['description'])

    def test_infobox_required(self):
        self.assertIsNone(extract('<p>A series of video games.</p>', 'Series', 'Series'))

    def test_sourced_fields_and_prose(self):
        html = '''<table class="infobox ib-video-game"><tr><th>Platforms</th><td>GameCube</td></tr>
        <tr><th>Series</th><td>Test Series</td></tr><tr><th>Genre</th><td>Adventure</td></tr></table>
        <p>A test video game with a sufficiently detailed introduction that describes exploration and adventures in a haunted mansion.<sup class="reference">[1]</sup></p>'''
        game = extract(html, 'Test Game', 'Test_Game')
        self.assertEqual('GameCube', game['platforms'])
        self.assertEqual('Test Series', game['series'])
        self.assertEqual('Adventure', game['genres'])
        self.assertNotIn('[1]', game['description'])
        self.assertEqual(game['id'], extract(html, 'Test Game', 'Test_Game')['id'])
        self.assertEqual('https://en.wikipedia.org/wiki/Test_Game', game['source_url'])


if __name__ == '__main__':
    unittest.main()
