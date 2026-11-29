using System.Threading;
using System.Threading.Tasks;
using AoiStation;

namespace SeamFixture
{
    public sealed class GradeConflictDetector : IFrameDetector
    {
        readonly bool pass;
        public GradeConflictDetector(bool pass){this.pass=pass;}
        public string Version=>"TEST/grade-conflict/1";
        public void ValidateRecipe(int camera,Recipe recipe){}
        public Task<Reply> InspectAsync(Job job,CancellationToken token)
        {
            var outcome=new FrameOutcome{Pass=pass,Grade=pass?"NG":"OK",Error="",ObjectCount=1,ElapsedMs=2.5};
            return Task.FromResult(new Reply{Key=job.Key,Outcome=outcome});
        }
    }
}
