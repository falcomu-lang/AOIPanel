using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace AoiStation
{
    internal static class RecipeChecksum
    {
        // JavaScriptSerializer uses reflection enumeration order, which the desktop CLR
        // can change when its reflection cache is rebuilt. Use the original declaration
        // order explicitly, including nested RecipeFile, CellMap, Box and PackageEntry.
        static object Fields(object value)
        {
            if(value==null || value is string || value is byte[] || value.GetType().IsValueType)return value;
            var result=new Dictionary<string,object>();
            if(value is IDictionary dictionary)
            {
                foreach(DictionaryEntry pair in dictionary)result.Add((string)pair.Key,Fields(pair.Value));
                return result;
            }
            if(value is Array array)return array.Cast<object>().Select(Fields).ToArray();
            foreach(var field in value.GetType().GetProperties(BindingFlags.Public|BindingFlags.Instance).OrderBy(p=>p.MetadataToken))
            {
                if(value is Recipe recipe && field.Name==nameof(Recipe.Packages) && recipe.Packages==null)continue;
                result.Add(field.Name,Fields(field.GetValue(value)));
            }
            return result;
        }

        internal static string Compute(Recipe recipe,bool legacy=false)
        {
            object data;
            if(!legacy)data=Fields(recipe);
            else if(recipe.Packages!=null)data=recipe;
            else data=new {recipe.Name,recipe.Version,recipe.Hash,recipe.Original,recipe.Parameters,recipe.Stages};
            using(var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(Json.Write(data)))).Replace("-","");
        }
    }
}
