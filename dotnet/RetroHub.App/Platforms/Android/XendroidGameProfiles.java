package local.retrohub.emulation;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.util.ArrayList;
import java.util.List;
import java.util.function.Predicate;

/** Selects a recommendation from this Android core's bundled catalogue for a single launch. */
final class XendroidGameProfiles {
    private XendroidGameProfiles() {}

    static List<String> arguments(String json, String title, int sdk, String manufacturer, String model,
                                  List<String> launchArgs, Predicate<String> userOverrides) throws JSONException {
        JSONObject catalog = new JSONObject(json);
        List<String> result = new ArrayList<>();
        if (!"xendroid-settings-profiles".equals(catalog.getString("format")) || catalog.getInt("version") != 1)
            return result;
        JSONArray profiles = catalog.getJSONArray("profiles");
        for (int i = 0; i < profiles.length(); i++) {
            JSONObject profile = profiles.getJSONObject(i);
            if (!contains(profile.getJSONArray("titleIds"), title) ||
                !matchesDevice(profile.optJSONObject("requires"), sdk, manufacturer, model)) continue;
            JSONObject settings = profile.getJSONObject("settings");
            for (var keys = settings.keys(); keys.hasNext();) {
                String name = keys.next();
                int separator = name.indexOf('|');
                if (separator <= 0 || separator == name.length() - 1 || userOverrides.test(name)) continue;
                String flag = "--" + name.substring(separator + 1) + "=";
                if (launchArgs.stream().noneMatch(arg -> arg.startsWith(flag)))
                    result.add(flag + settings.getString(name));
            }
            // Profiles for the same title can be alternatives for different hardware.
            break;
        }
        return result;
    }

    private static boolean contains(JSONArray choices, String value) throws JSONException {
        for (int i = 0; i < choices.length(); i++)
            if (choices.getString(i).equalsIgnoreCase(value)) return true;
        return false;
    }

    private static boolean matchesDevice(JSONObject requirements, int sdk, String manufacturer,
                                         String model) throws JSONException {
        if (requirements == null) return true;
        for (var keys = requirements.keys(); keys.hasNext();) {
            String key = keys.next();
            if (requirements.isNull(key)) continue;
            JSONArray choices = requirements.optJSONArray(key);
            if (choices != null && choices.length() == 0) continue;
            switch (key) {
                case "minAndroidSdk":
                    if (sdk < requirements.getInt(key)) return false;
                    break;
                case "manufacturers":
                    if (choices == null || !contains(choices, manufacturer)) return false;
                    break;
                case "models":
                    if (choices == null || !contains(choices, model)) return false;
                    break;
                default:
                    // The GPU and active driver are only known after native startup.
                    return false;
            }
        }
        return true;
    }
}
